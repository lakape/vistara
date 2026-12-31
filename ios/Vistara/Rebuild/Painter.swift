import Foundation
import simd

/// Paints a surface with the photos. Each tile of the atlas takes its detail from the photo that shows it best and its tone from several, so nothing
/// jumps where one photo ends. What no photo shows continues from its surroundings.
final class Painter {
    /// So many photos are kept for each tile. The others help where the best one is hidden behind something.
    private static let most = 4

    private let atlas: Atlas
    private let eyes: [Eye]
    /// What each photo really shows, 0 where that is not sure.
    private let seen: [DepthPicture]
    private let work: Work

    /// For each tile the numbers of its photos, the best one first, or -1, and how well they show it.
    private let views: Store<Int32>
    private let scores: Store<Float>
    private let tones: Store<SIMD3<Float>>
    /// What a photo has to be multiplied with at a tile, for each of its photos.
    private let factors: Store<SIMD3<Float>>
    private var small: [Pixels?] = []
    private(set) var pictures: [Store<SIMD4<UInt8>>] = []

    init(_ atlas: Atlas, _ eyes: [Eye], _ seen: [DepthPicture], _ work: Work) {
        (self.atlas, self.eyes, self.seen, self.work) = (atlas, eyes, seen, work)
        let count = atlas.tiles.count * Self.most
        (views, scores) = (Store(-1, count: count), Store(0, count: count))
        (tones, factors) = (Store(.zero, count: atlas.tiles.count), Store(.one, count: count))
    }

    /// `photo` gives a photo, about so wide if a width is given. `light` is exposure time times sensitivity of each photo, if known.
    func paint(light: [Double?], until: (Double, Double, Double), photo: (Int, Int?) -> Pixels?) throws {
        work.step(to: until.0)
        try choose()
        work.step(to: until.1)
        small = try work.map(eyes.count) { i in photo(i, 80).map(Self.blurred) }
        try balance(light)
        try mix()
        try fill()
        try settle()
        work.step(to: until.2)
        try draw(photo)
        try finish()
        small = []
    }

    // MARK: Which photo shows what

    /// How much farther a place may be than what the photo shows there. A surface seen from the side changes its depth quickly.
    private static func tolerance(_ eye: Eye, _ depth: DepthPicture, _ place: SIMD3<Float>, _ normal: SIMD3<Float>, _ z: Float) -> Float {
        let (n, ray) = (eye.local(normal), eye.local(place - eye.place) / z)
        let across: Float = abs(n.x) / (eye.focal.x * Float(depth.width))
        let along: Float = abs(n.y) / (eye.focal.y * Float(depth.height))
        let slope: Float = z * max(across, along) / max(abs(simd_dot(n, ray)), 0.05)
        return 0.025 + 0.01 * z + 1.5 * slope
    }

    /// Whether nothing stands in front of a place. `at` is what `Eye.see` says.
    @inline(__always)
    private static func shows(_ depth: DepthPicture, _ at: SIMD3<Float>, _ tolerance: Float) -> Bool {
        let (x, y) = (at.x * Float(depth.width), at.y * Float(depth.height))
        guard at.z > 0.1, x >= 1, y >= 1, x < Float(depth.width - 1), y < Float(depth.height - 1) else { return false }
        let near = Float(depth.values.at[Int(y) * depth.width + Int(x)]) / 1000
        guard near > 0, abs(near - at.z) < tolerance else { return false }
        // Close to the edge of something in front, the photo may already show that.
        let first = Int(y - 0.5) * depth.width + Int(x - 0.5)
        for i in [first, first + 1, first + depth.width, first + depth.width + 1] {
            let other = Float(depth.values.at[i]) / 1000
            if other > 0, other < at.z - tolerance { return false }
        }
        return true
    }

    private func choose() throws {
        let (most, atlas, eyes, seen, views, scores) = (Self.most, atlas, eyes, seen, views, scores)
        try work.each(atlas.charts.count) { number in
            let range = atlas.ranges[number]
            guard !range.isEmpty else { return }
            var (low, high) = (SIMD3<Float>(repeating: .infinity), SIMD3<Float>(repeating: -.infinity))
            for tile in atlas.tiles[range] { (low, high) = (simd_min(low, tile.place), simd_max(high, tile.place)) }
            let (middle, radius) = ((low + high) / 2, simd_distance(low, high) / 2 + 0.05)
            for view in eyes.indices where eyes[view].reaches(middle, radius) {
                let (eye, depth) = (eyes[view], seen[view])
                for t in range {
                    let tile = atlas.tiles[t]
                    let way = eye.place - tile.place
                    let far = simd_length(way)
                    let facing = simd_dot(way, tile.normal) / far
                    guard facing > 0.12 else { continue }
                    let at = eye.see(tile.place)
                    guard at.z > 0.1, at.x > 0, at.y > 0, at.x < 1, at.y < 1,
                          Self.shows(depth, at, Self.tolerance(eye, depth, tile.place, tile.normal, at.z)) else { continue }
                    // Less at the edge of a photo, where it is darker and less sharp.
                    let inside: Float = min(min(at.x, 1 - at.x), min(at.y, 1 - at.y))
                    let score: Float = facing * min(1, 8 * inside + 0.2) / (max(far, 0.7) * max(far, 0.7))
                    var k = (t + 1) * most
                    while k > t * most, scores[k - 1] < score {
                        k -= 1
                        if k + 1 < (t + 1) * most { (scores[k + 1], views[k + 1]) = (scores[k], views[k]) }
                    }
                    if k < (t + 1) * most { (scores[k], views[k]) = (score, Int32(view)) }
                }
            }
        }
    }

    // MARK: Brightness

    /// sRGB to light, and back from the square root of light.
    private static let linear: Store<Float> = {
        let table = Store<Float>(0, count: 256)
        for i in 0..<256 {
            let c = Float(i) / 255
            table[i] = c <= 0.04045 ? c / 12.92 : powf((c + 0.055) / 1.055, 2.4)
        }
        return table
    }()
    private static let bytes: Store<UInt8> = {
        let table = Store<UInt8>(0, count: 4096)
        for i in 0..<4096 {
            let c = powf(Float(i) / 4095, 2)
            table[i] = UInt8((c <= 0.0031308 ? c * 12.92 : 1.055 * powf(c, 1 / 2.4) - 0.055) * 255 + 0.5)
        }
        return table
    }()

    private static func pixel(_ light: SIMD3<Float>, _ last: UInt8 = 255) -> SIMD4<UInt8> {
        let c = simd_clamp(light, .zero, .one)
        let i = SIMD3<Int32>(SIMD3(c.x.squareRoot(), c.y.squareRoot(), c.z.squareRoot()) * 4095)
        return [bytes.at[Int(i.x)], bytes.at[Int(i.y)], bytes.at[Int(i.z)], last]
    }

    @inline(__always)
    private static func light(_ p: SIMD4<UInt8>) -> SIMD3<Float> { [linear.at[Int(p.x)], linear.at[Int(p.y)], linear.at[Int(p.z)]] }

    /// The light at a place of a photo, 0 to 1 from its upper left corner.
    @inline(__always)
    private static func light(_ photo: Pixels, _ u: Float, _ v: Float) -> SIMD3<Float> {
        let (wide, high) = (Float(photo.width), Float(photo.height))
        let x: Float = max(0, min(wide - 1.001, u * wide - 0.5))
        let y: Float = max(0, min(high - 1.001, v * high - 0.5))
        let (x0, y0) = (Int(x), Int(y))
        let (s, t, i) = (x - Float(x0), y - Float(y0), y0 * photo.width + x0)
        let values = photo.values.at
        let above: SIMD3<Float> = light(values[i]) * (1 - s) + light(values[i + 1]) * s
        let below: SIMD3<Float> = light(values[i + photo.width]) * (1 - s) + light(values[i + photo.width + 1]) * s
        return above * (1 - t) + below * t
    }

    private static func blurred(_ photo: Pixels) -> Pixels {
        let result = Store(SIMD4<UInt8>.zero, count: photo.values.count)
        for y in 0..<photo.height {
            for x in 0..<photo.width {
                var (sum, weight) = (SIMD3<Float>.zero, Float(0))
                for dy in -1...1 {
                    for dx in -1...1 where x + dx >= 0 && y + dy >= 0 && x + dx < photo.width && y + dy < photo.height {
                        let w: Float = (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1)
                        sum += w * light(photo.values[(y + dy) * photo.width + x + dx])
                        weight += w
                    }
                }
                result[y * photo.width + x] = pixel(sum / weight)
            }
        }
        return Pixels(width: photo.width, height: photo.height, values: result)
    }

    /// What the small photo shows at a tile.
    private func tone(_ view: Int, _ place: SIMD3<Float>) -> SIMD3<Float>? {
        guard let photo = small[view] else { return nil }
        let at = eyes[view].see(place)
        return Self.light(photo, at.x, at.y)
    }

    /// The camera chose another brightness and another white for each photo. What several photos show says how they differ, and the exposure helps.
    /// In the end each place gets the brightness that the photos around it have, like for an eye that gets used to a dark room.
    private func balance(_ light: [Double?]) throws {
        let most = Self.most
        let known = light.compactMap { $0 }.filter { $0 > 0 }.sorted()
        let usual = known.isEmpty ? 1 : known[known.count / 2]
        let first = light.map { l in SIMD3<Float>(repeating: l.map { $0 > 0 ? Float(max(-3, min(3, log($0 / usual)))) : 0 } ?? 0) }

        // Every few tiles, the logarithm of what their photos show.
        let step = max(1, atlas.tiles.count / 20_000)
        let looks = try work.map(atlas.tiles.count / step) { i -> [(view: Int, look: SIMD3<Float>)] in
            let t = i * step
            return (t * most..<(t + 1) * most).compactMap { k in
                guard views[k] >= 0, let tone = tone(Int(views[k]), atlas.tiles[t].place), tone.min() > 0.004, tone.max() < 0.9 else { return nil }
                return (Int(views[k]), SIMD3(logf(tone.x), logf(tone.y), logf(tone.z)))
            }
        }.filter { $0.count > 1 }
        var gains = first
        for _ in 0..<30 {
            var sums = first.map { $0 * 3 }
            var weights = [Float](repeating: 3, count: gains.count)
            for look in looks {
                let mean = look.reduce(SIMD3<Float>.zero) { $0 + $1.look - gains[$1.view] } / Float(look.count)
                for (view, look) in look {
                    let off = look - mean - gains[view]
                    // Shine and what has moved say nothing about the camera.
                    let w = 1 / (1 + simd_length_squared(off) * 25)
                    sums[view] += w * (look - mean)
                    weights[view] += w
                }
            }
            for i in gains.indices { gains[i] = sums[i] / weights[i] }
        }

        let size: Float = 0.6
        var around: [Cell: SIMD4<Float>] = [:]
        for t in stride(from: 0, to: atlas.tiles.count, by: max(1, step / 4)) {
            for k in t * most..<(t + 1) * most where views[k] >= 0 {
                around[cell(atlas.tiles[t].place, size), default: .zero] += SIMD4(gains[Int(views[k])], 1) * scores[k]
            }
        }
        for _ in 0..<2 {
            var next: [Cell: SIMD4<Float>] = [:]
            for (at, sum) in around {
                for i in 0..<27 {
                    let way = Cell(Int32(i % 3), Int32(i / 3 % 3), Int32(i / 9)) &- 1
                    let steps: Int32 = abs(way.x) + abs(way.y) + abs(way.z)
                    next[at &+ way, default: .zero] += sum / Float(1 << steps)
                }
            }
            around = next
        }
        try work.each(atlas.ranges.count) { number in
            for t in atlas.ranges[number] {
                let place = atlas.tiles[t].place / size - 0.5
                let corner = place.rounded(.down)
                let share = place - corner
                var sum = SIMD4<Float>.zero
                for i in 0..<8 {
                    let way = SIMD3<Int32>(Int32(i & 1), Int32(i >> 1 & 1), Int32(i >> 2))
                    let (wx, wy, wz) = (way.x == 0 ? 1 - share.x : share.x, way.y == 0 ? 1 - share.y : share.y, way.z == 0 ? 1 - share.z : share.z)
                    let w: Float = wx * wy * wz
                    if let there = around[Cell(corner) &+ way], there.w > 0 { sum += w * there / there.w }
                }
                let here = sum.w > 0 ? SIMD3(sum.x, sum.y, sum.z) / sum.w : .zero
                for k in t * most..<(t + 1) * most where views[k] >= 0 {
                    let off = here - gains[Int(views[k])]
                    factors[k] = SIMD3(expf(off.x), expf(off.y), expf(off.z))
                }
            }
        }
    }

    /// The tone of each tile, from all of its photos. One that says something quite different hardly counts.
    private func mix() throws {
        let most = Self.most
        try work.each(atlas.ranges.count) { number in
            for t in atlas.ranges[number] {
                var looks: [(k: Int, look: SIMD3<Float>, level: Float)] = []
                for k in t * most..<(t + 1) * most where views[k] >= 0 {
                    guard let tone = tone(Int(views[k]), atlas.tiles[t].place) else {
                        (scores[k], views[k]) = (0, -1)
                        continue
                    }
                    let look = tone * factors[k]
                    looks.append((k, look, logf(max(simd_dot(look, [0.2, 0.7, 0.1]), 0.002))))
                }
                guard !looks.isEmpty else { continue }
                let middle = looks.map(\.level).sorted()[looks.count / 2]
                var (sum, weight) = (SIMD3<Float>.zero, Float(0))
                for (k, look, level) in looks {
                    let off = (level - middle) / 0.25
                    let sure = 1 / (1 + off * off)
                    scores[k] *= sure
                    sum += look * scores[k]
                    weight += scores[k]
                }
                tones[t] = sum / max(weight, 1e-12)
            }
        }
    }

    // MARK: What no photo shows

    private func isKnown(_ t: Int) -> Bool { (t * Self.most..<(t + 1) * Self.most).contains { views[$0] >= 0 } }

    /// The tile beside another one on the same chart, or -1.
    private func beside(_ tile: Atlas.Tile, _ dx: Int32, _ dy: Int32) -> Int {
        let page = atlas.pages[Int(tile.page)]
        let (x, y) = (Int(tile.x + dx), Int(tile.y + dy))
        guard x >= 0, y >= 0, x < page.width / Atlas.tile, y < page.height / Atlas.tile else { return -1 }
        let other = Int(page.tiles[y * page.width / Atlas.tile + x])
        return other >= 0 && atlas.tiles[other].chart == tile.chart ? other : -1
    }

    private static let sides: [(Int32, Int32)] = [(1, 0), (-1, 0), (0, 1), (0, -1)]

    private func fill() throws {
        let tiles = atlas.tiles
        var open = tiles.indices.filter { !isKnown($0) }
        guard !open.isEmpty, open.count < tiles.count else {
            for t in open { tones[t] = SIMD3(repeating: 0.4) }
            return
        }
        let lost = open
        // First what looks to the same side, so that a floor goes on as a floor.
        func side(_ n: SIMD3<Float>) -> Int32 {
            let a = abs(n)
            return a.y >= a.x && a.y >= a.z ? (n.y > 0 ? 0 : 1) : a.x > a.z ? (n.x > 0 ? 2 : 3) : (n.z > 0 ? 4 : 5)
        }
        for (size, isStrict) in [(Float(0.15), true), (0.4, true), (0.15, false), (1, true), (0.4, false), (3, false), (1000, false)] where !open.isEmpty {
            func key(_ t: Int) -> SIMD4<Int32> { SIMD4(cell(tiles[t].place, size), isStrict ? side(tiles[t].normal) : 0) }
            var known: [SIMD4<Int32>: SIMD4<Float>] = [:]
            let wanted = Set(open.map(key))
            for t in tiles.indices where isKnown(t) {
                let key = key(t)
                if wanted.contains(key) { known[key, default: .zero] += SIMD4(tones[t], 1) }
            }
            open.removeAll { t in
                guard let sum = known[key(t)] else { return false }
                tones[t] = SIMD3(sum.x, sum.y, sum.z) / sum.w
                return true
            }
        }
        // Then smooth, so that the boxes do not show.
        for _ in 0..<40 {
            let next = try work.map(lost.count / 512 + 1) { part in
                lost[min(lost.count, part * 512)..<min(lost.count, (part + 1) * 512)].map { t -> SIMD3<Float> in
                    var (sum, count) = (tones[t], Float(1))
                    for (dx, dy) in Self.sides {
                        let other = beside(tiles[t], dx, dy)
                        if other >= 0 {
                            sum += tones[other]
                            count += 1
                        }
                    }
                    return sum / count
                }
            }
            for (t, tone) in zip(lost, next.joined()) { tones[t] = tone }
        }
    }

    /// Neighbours better share a photo, as each change of it can be seen.
    private func settle() throws {
        let most = Self.most
        var chosen = Store<Int32>(-1, count: atlas.tiles.count)
        for t in atlas.tiles.indices {
            chosen[t] = (t * most..<(t + 1) * most).filter { views[$0] >= 0 }.max { scores[$0] < scores[$1] }.map { views[$0] } ?? -1
        }
        for _ in 0..<12 {
            let next = Store<Int32>(-1, count: atlas.tiles.count)
            try work.each(atlas.ranges.count) { number in
                for t in atlas.ranges[number] where chosen[t] >= 0 {
                    let around = Self.sides.map { beside(atlas.tiles[t], $0.0, $0.1) }
                    let best = (t * most..<(t + 1) * most).reduce(Float(0)) { max($0, scores[$1]) }
                    var top: Float = -1
                    for k in t * most..<(t + 1) * most where views[k] >= 0 {
                        var value = scores[k] / max(best, 1e-12)
                        for other in around where other >= 0 && chosen[other] == views[k] { value += 0.3 }
                        if value > top { (top, next[t]) = (value, views[k]) }
                    }
                }
            }
            chosen = next
        }
        for t in atlas.tiles.indices where chosen[t] >= 0 {
            for k in t * most..<(t + 1) * most where views[k] == chosen[t] {
                (views[k], views[t * most]) = (views[t * most], views[k])
                (scores[k], scores[t * most]) = (scores[t * most], scores[k])
                (factors[k], factors[t * most]) = (factors[t * most], factors[k])
            }
        }
    }

    // MARK: Pixels

    /// The tones of a tile and of those to its right and below, and so on, for each of its pixels.
    private func tone(of tile: Atlas.Tile, _ number: Int, _ body: (Int, Int, SIMD3<Float>) -> Void) {
        let size = Atlas.tile
        var near = [SIMD3<Float>?](repeating: nil, count: 9)
        for i in 0..<9 {
            let other = i == 4 ? number : beside(tile, Int32(i % 3) - 1, Int32(i / 3) - 1)
            if other >= 0 { near[i] = tones[other] }
        }
        for y in 0..<size {
            for x in 0..<size {
                let s: Float = (Float(x) + 0.5) / Float(size) - 0.5
                let t: Float = (Float(y) + 0.5) / Float(size) - 0.5
                var (sum, weight) = (SIMD3<Float>.zero, Float(0))
                for (dx, wx) in [(0, 1 - abs(s)), (s < 0 ? -1 : 1, abs(s))] {
                    for (dy, wy) in [(0, 1 - abs(t)), (t < 0 ? -1 : 1, abs(t))] {
                        guard let tone = near[(dy + 1) * 3 + dx + 1] else { continue }
                        sum += tone * wx * wy
                        weight += wx * wy
                    }
                }
                body(x, y, sum / weight)
            }
        }
    }

    private func draw(_ photo: (Int, Int?) -> Pixels?) throws {
        let (most, size) = (Self.most, Atlas.tile)
        pictures = atlas.pages.map { Store(.zero, count: $0.width * $0.height) }
        var pairs: [(key: Int32, value: Int32)] = []
        for k in 0..<views.count where views[k] >= 0 { pairs.append((views[k], Int32(k))) }
        let of = Buckets(pairs)
        pairs = []
        // Two photos may show the same tile. Each tile belongs to one of these locks.
        let locks = (0..<256).map { _ in NSLock() }
        try work.each(eyes.count) { view in
            let mine = of[Int32(view)]
            guard !mine.isEmpty, let small = small[view], let photo = photo(view, nil) else { return }
            let (eye, depth) = (eyes[view], seen[view])
            for k in mine {
                let (t, rank) = (Int(k) / most, UInt8(Int(k) % most + 1))
                let tile = atlas.tiles[t]
                let (page, chart, picture) = (atlas.pages[Int(tile.page)], atlas.charts[Int(tile.chart)], pictures[Int(tile.page)])
                let (left, top) = (Int(tile.x) * size, Int(tile.y) * size)
                let tolerance = Self.tolerance(eye, depth, tile.place, tile.normal, eye.see(tile.place).z)
                let factor = factors[Int(k)]
                locks[t & 255].lock()
                defer { locks[t & 255].unlock() }
                tone(of: tile, t) { dx, dy, tone in
                    let (x, y) = (left + dx, top + dy)
                    let i = y * page.width + x
                    let height = page.heights.at[i]
                    let before = picture.at[i].w
                    guard height != Atlas.empty, before == 0 || before > rank else { return }
                    let at = eye.see(atlas.point(chart, x, y, height: height))
                    guard Self.shows(depth, at, tolerance) else { return }
                    let base = simd_max(Self.light(small, at.x, at.y) * factor, SIMD3(repeating: 1e-4))
                    let ratio = simd_clamp(tone / base, SIMD3(repeating: 0.5), SIMD3(repeating: 2))
                    let light: SIMD3<Float> = Self.light(photo, at.x, at.y) * factor
                    picture.at[i] = Self.pixel(light * ratio, rank)
                }
            }
        }
    }

    /// Fills the pixels no photo reached, and those around each chart, which a graphics card mixes in at its border.
    private func finish() throws {
        let size = Atlas.tile
        try work.each(atlas.ranges.count) { number in
            for t in atlas.ranges[number] {
                let tile = atlas.tiles[t]
                let (page, picture) = (atlas.pages[Int(tile.page)], pictures[Int(tile.page)])
                tone(of: tile, t) { dx, dy, tone in
                    let y = Int(tile.y) * size + dy
                    let i = y * page.width + Int(tile.x) * size + dx
                    if page.heights.at[i] == Atlas.empty { picture.at[i].w = 0 } else if picture.at[i].w == 0 { picture.at[i] = Self.pixel(tone) } else { picture.at[i].w = 255 }
                }
            }
        }
        for (page, picture) in zip(atlas.pages, pictures) {
            for round in 1...UInt8(6) {
                try work.each(page.height) { y in
                    for x in 0..<page.width where picture.at[y * page.width + x].w == 0 {
                        var (sum, count) = (SIMD4<Int32>.zero, Int32(0))
                        for (dx, dy) in [(1, 0), (-1, 0), (0, 1), (0, -1)] where x + dx >= 0 && y + dy >= 0 && x + dx < page.width && y + dy < page.height {
                            let other = picture.at[(y + dy) * page.width + x + dx]
                            // Only what was there before this round.
                            if other.w > 255 - round {
                                sum &+= SIMD4<Int32>(truncatingIfNeeded: other)
                                count += 1
                            }
                        }
                        if count > 0 { picture.at[y * page.width + x] = SIMD4(UInt8(sum.x / count), UInt8(sum.y / count), UInt8(sum.z / count), 255 - round) }
                    }
                }
            }
            try work.each(page.height) { y in
                for x in 0..<page.width { picture.at[y * page.width + x].w = 255 }
            }
        }
    }
}
