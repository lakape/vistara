import Foundation
import simd

/// Cuts a surface into nearly flat charts and lays them side by side in a few square pictures, like core/src/Import/ColorAtlas.cs.
/// Colours are chosen for tiles of 8 by 8 pixels, so every chart begins at the edge of a tile.
final class Atlas {
    static let tile = 8
    private static let padding = 2
    /// Larger charts would waste more of the picture.
    private static let reach: Float = 1.6

    struct Chart {
        var triangles: [Int32] = []
        /// To the right and down in the picture, and out of it.
        var u = SIMD3<Float>.zero, v = SIMD3<Float>.zero, normal = SIMD3<Float>.zero
        var low = SIMD2<Float>.zero, size = SIMD2<Float>.zero
        /// Where it lies, in tiles.
        var page = 0, x = 0, y = 0, width = 0, height = 0
        /// The heights of its pixels are counted from here.
        var level: Float = 0
    }

    struct Page {
        /// In pixels.
        let width, height: Int
        /// How far each pixel is out of the plane of its chart, in quarters of a millimetre.
        let heights: Store<Int16>
        /// The tile in each square of 8 by 8 pixels, or -1.
        let tiles: Store<Int32>
    }

    struct Tile {
        let chart: Int32
        let page: Int32
        /// Counted in tiles.
        let x, y: Int32
        let place, normal: SIMD3<Float>
    }

    static let empty = Int16.min
    private static let step: Float = 0.00025

    private(set) var shape: Shape
    /// Metres per pixel.
    private(set) var texel: Float
    private(set) var charts: [Chart] = []
    private(set) var pages: [Page] = []
    private(set) var tiles: [Tile] = []
    /// The tiles of each chart.
    private(set) var ranges: [Range<Int>] = []

    private var chartOf: [Int32]
    private let flat: [SIMD3<Float>]
    private let areas: [Float]
    private var smooth: [SIMD3<Float>]

    init(_ shape: Shape, texel: Float, side: Int, most: Int, _ work: Work) throws {
        (self.shape, self.texel) = (shape, texel)
        let normals = shape.triangles.indices.map { shape.normal($0) }
        areas = normals.map { simd_length($0) / 2 }
        flat = normals.map(unit)
        smooth = flat
        chartOf = [Int32](repeating: -1, count: normals.count)
        let neighbours = Self.neighbours(shape.triangles)
        for _ in 0..<2 {
            let before = smooth
            smooth = try work.map(before.count) { t in
                var sum = before[t] * areas[t]
                for k in 0..<3 {
                    let other = Int(neighbours[t][k])
                    if other >= 0, simd_dot(before[t], before[other]) > 0.5 { sum += before[other] * areas[other] }
                }
                return simd_length_squared(sum) > 0 ? simd_normalize(sum) : before[t]
            }
        }
        try cut(neighbours, work)
        pack(side: side, most: most)
        try draw(work)
    }

    /// The triangle across each edge, or -1.
    private static func neighbours(_ triangles: [SIMD3<UInt32>]) -> [SIMD3<Int32>] {
        var result = [SIMD3<Int32>](repeating: [-1, -1, -1], count: triangles.count)
        var open = [SIMD2<UInt32>: Int32](minimumCapacity: triangles.count)
        for (i, t) in triangles.enumerated() {
            for k in 0..<3 {
                let (a, b) = (t[k], t[(k + 1) % 3])
                let key = SIMD2(min(a, b), max(a, b))
                if let other = open.removeValue(forKey: key) {
                    if Int(other / 3) == i { continue }
                    result[i][k] = other / 3
                    result[Int(other / 3)][Int(other % 3)] = Int32(i)
                } else { open[key] = Int32(i * 3 + k) }
            }
        }
        return result
    }

    // MARK: Charts

    private func cut(_ neighbours: [SIMD3<Int32>], _ work: Work) throws {
        let order = shape.triangles.indices.filter { areas[$0] > 1e-9 }.sorted { (areas[$1], $0) < (areas[$0], $1) }
        let middles = shape.triangles.indices.map { t -> SIMD3<Float> in
            let (a, b, c) = shape.corners(t)
            return (a + b + c) / 3
        }
        var strict: Float = 0.7
        while true {
            let first = charts.count
            for seed in order where chartOf[seed] < 0 {
                let number = Int32(charts.count)
                var (chart, normal, sum, at) = (Chart(), smooth[seed], smooth[seed] * areas[seed], 0)
                chartOf[seed] = number
                chart.triangles = [Int32(seed)]
                while at < chart.triangles.count {
                    let around = neighbours[Int(chart.triangles[at])]
                    at += 1
                    for k in 0..<3 where around[k] >= 0 {
                        let t = Int(around[k])
                        guard chartOf[t] < 0, areas[t] > 1e-9, simd_dot(smooth[t], normal) > strict, simd_dot(flat[t], normal) > 0.2,
                              simd_distance(middles[t], middles[seed]) < Self.reach else { continue }
                        chartOf[t] = number
                        chart.triangles.append(Int32(t))
                        sum += smooth[t] * areas[t]
                        normal = unit(sum)
                    }
                }
                chart.normal = normal
                charts.append(chart)
            }
            absorb(from: first, neighbours)
            let fresh = first..<charts.count
            let placed = try work.map(fresh.count) { split(place(charts[fresh.lowerBound + $0])) }
            for (i, (chart, over)) in zip(fresh, placed) {
                charts[i] = chart
                for t in over { chartOf[Int(t)] = -1 }
            }
            charts.removeAll { $0.triangles.isEmpty }
            for (i, chart) in charts.enumerated() { for t in chart.triangles { chartOf[Int(t)] = Int32(i) } }
            if placed.allSatisfy(\.over.isEmpty) { return }
            strict = min(0.95, strict + 0.05)
        }
    }

    /// Gives the triangles of very small charts to a neighbour.
    private func absorb(from first: Int, _ neighbours: [SIMD3<Int32>]) {
        for i in first..<charts.count where charts[i].triangles.count <= 6 {
            charts[i].triangles = charts[i].triangles.filter { t in
                for k in 0..<3 where neighbours[Int(t)][k] >= 0 {
                    let other = Int(chartOf[Int(neighbours[Int(t)][k])])
                    guard other >= first, other != i, charts[other].triangles.count > 6, simd_dot(flat[Int(t)], charts[other].normal) > 0.35 else { continue }
                    charts[other].triangles.append(t)
                    chartOf[Int(t)] = Int32(other)
                    return false
                }
                return true
            }
        }
    }

    /// Turns a chart so that its rectangle is small.
    private func place(_ chart: Chart) -> Chart {
        guard !chart.triangles.isEmpty else { return chart }
        var chart = chart
        let axis: SIMD3<Float> = abs(chart.normal.y) < 0.9 ? [0, 1, 0] : [0, 0, -1]
        let v = -simd_normalize(axis - simd_dot(axis, chart.normal) * chart.normal)
        let u = simd_cross(chart.normal, v)
        let points = Set(chart.triangles.flatMap { t in (0..<3).map { shape.triangles[Int(t)][$0] } }).map { shape.vertices[Int($0)] }
        let spots = points.map { SIMD2(simd_dot($0, u), simd_dot($0, v)) }
        var smallest = Float.infinity
        for turn in 0..<18 {
            let (cos, sin) = (cosf(Float(turn) * .pi / 36), sinf(Float(turn) * .pi / 36))
            var (low, high) = (SIMD2<Float>(repeating: .infinity), SIMD2<Float>(repeating: -.infinity))
            for p in spots {
                let q = SIMD2(cos * p.x + sin * p.y, cos * p.y - sin * p.x)
                (low, high) = (simd_min(low, q), simd_max(high, q))
            }
            let size = high - low
            // Not turned unless it saves a tenth.
            guard size.x * size.y < smallest * 0.9 else { continue }
            smallest = size.x * size.y
            (chart.u, chart.v, chart.low, chart.size) = (cos * u + sin * v, cos * v - sin * u, low, size)
        }
        if chart.size.y > chart.size.x {
            // Lying down, all charts fit into flat rows.
            (chart.u, chart.v) = (chart.v, -chart.u)
            (chart.low, chart.size) = ([chart.low.y, -chart.low.x - chart.size.x], [chart.size.y, chart.size.x])
        }
        let levels = points.map { simd_dot($0, chart.normal) }
        chart.level = (levels.min()! + levels.max()!) / 2
        return chart
    }

    /// Takes out triangles that would cover others of the same chart.
    private func split(_ chart: Chart) -> (chart: Chart, over: [Int32]) {
        guard chart.triangles.count > 2 else { return (chart, []) }
        let fine = max(0.008, max(chart.size.x, chart.size.y) / 1000)
        let (width, height) = (Int(chart.size.x / fine) + 1, Int(chart.size.y / fine) + 1)
        var used = [Bool](repeating: false, count: width * height)
        var over: [Int32] = []
        var kept = chart
        kept.triangles = chart.triangles.filter { t in
            let (a, b, c) = spots(Int(t), chart, fine)
            var (all, taken) = (0, 0)
            Self.raster(a, b, c, width, height) { x, y, p, q, r in
                guard min(p, q, r) > 0.02 else { return }
                all += 1
                if used[y * width + x] { taken += 1 }
            }
            if taken * 4 > all {
                over.append(t)
                return false
            }
            Self.raster(a, b, c, width, height) { x, y, _, _, _ in used[y * width + x] = true }
            return true
        }
        if over.isEmpty || kept.triangles.isEmpty { return (chart, []) }
        return (place(kept), over)
    }

    /// The corners of a triangle in its chart, in units of this size.
    private func spots(_ t: Int, _ chart: Chart, _ size: Float) -> (SIMD2<Float>, SIMD2<Float>, SIMD2<Float>) {
        func at(_ p: SIMD3<Float>) -> SIMD2<Float> { (SIMD2(simd_dot(p, chart.u), simd_dot(p, chart.v)) - chart.low) / size }
        let (a, b, c) = shape.corners(t)
        return (at(a), at(b), at(c))
    }

    /// All pixels whose centre lies in a triangle, with the share of each corner.
    static func raster(_ a: SIMD2<Float>, _ b: SIMD2<Float>, _ c: SIMD2<Float>, _ width: Int, _ height: Int,
                       _ set: (Int, Int, Float, Float, Float) -> Void) {
        let (ab, ac) = (b - a, c - a)
        let det = ab.x * ac.y - ac.x * ab.y
        guard abs(det) > 1e-9 else { return }
        let (low, high) = (simd_min(a, simd_min(b, c)), simd_max(a, simd_max(b, c)))
        guard high.x > 0, high.y > 0, low.x < Float(width), low.y < Float(height) else { return }
        let first = simd_max((low - 0.5).rounded(.down), .zero)
        let last = simd_min((high - 0.5).rounded(.up), SIMD2<Float>(Float(width - 1), Float(height - 1)))
        let (x0, x1, y0, y1) = (Int(first.x), Int(last.x), Int(first.y), Int(last.y))
        guard x0 <= x1, y0 <= y1 else { return }
        for y in y0...y1 {
            for x in x0...x1 {
                let p = SIMD2<Float>(Float(x) + 0.5, Float(y) + 0.5) - a
                let q: Float = (p.x * ac.y - ac.x * p.y) / det
                let r: Float = (ab.x * p.y - p.x * ab.y) / det
                if q >= -1e-4, r >= -1e-4, q + r <= 1.0001 { set(x, y, 1 - q - r, q, r) }
            }
        }
    }

    // MARK: Pages

    private func pack(side: Int, most: Int) {
        while !fits(side / Self.tile, most) { texel *= 1.05 }
    }

    /// Lays the charts in rows, the highest first. `wide` counts tiles.
    private func fits(_ wide: Int, _ most: Int) -> Bool {
        var (total, widest) = (0, 1)
        for i in charts.indices {
            let size = charts[i].size / texel + Float(2 * Self.padding + Self.tile)
            (charts[i].width, charts[i].height) = (Int(size.x) / Self.tile, Int(size.y) / Self.tile)
            total += charts[i].width * charts[i].height
            widest = max(widest, charts[i].width)
        }
        guard widest <= wide, total <= wide * wide * most else { return false }
        let width = min(wide, max(widest, Int(Double(total).squareRoot() * 1.05) + 1))
        var (page, x, y, row, heights) = (0, 0, 0, 0, [Int]())
        for i in charts.indices.sorted(by: { (charts[$1].height, charts[$1].width, $0) < (charts[$0].height, charts[$0].width, $1) }) {
            if x + charts[i].width > width { (x, y, row) = (0, y + row, 0) }
            if y + charts[i].height > wide {
                heights.append(y)
                (page, x, y, row) = (page + 1, 0, 0, 0)
            }
            (charts[i].page, charts[i].x, charts[i].y) = (page, x, y)
            x += charts[i].width
            row = max(row, charts[i].height)
        }
        heights.append(y + row)
        guard heights.count <= most else { return false }
        pages = heights.map {
            Page(width: width * Self.tile, height: $0 * Self.tile, heights: Store(Self.empty, count: width * $0 * Self.tile * Self.tile), tiles: Store(-1, count: width * $0))
        }
        return true
    }

    /// Where a corner of a chart lies on its page, in pixels.
    private func corner(_ chart: Chart) -> SIMD2<Float> { SIMD2(Float(chart.x), Float(chart.y)) * Float(Self.tile) + Float(Self.padding) }

    func point(_ chart: Chart, _ x: Int, _ y: Int, height: Int16) -> SIMD3<Float> {
        let spot = SIMD2<Float>(Float(x) + 0.5, Float(y) + 0.5) - corner(chart)
        let at = spot * texel + chart.low
        let up: Float = chart.level + Float(height) * Self.step
        return chart.u * at.x + chart.v * at.y + chart.normal * up
    }

    /// Notes which pixels show what.
    private func draw(_ work: Work) throws {
        let made = try work.map(charts.count) { number -> [Tile] in
            let (chart, size) = (charts[number], Self.tile)
            let (page, corner) = (pages[chart.page], corner(chart))
            var normals = [SIMD3<Float>](repeating: .zero, count: chart.width * chart.height)
            for t in chart.triangles {
                let (a, b, c) = spots(Int(t), chart, texel)
                let (p, q, r) = shape.corners(Int(t))
                let levels = SIMD3<Float>(simd_dot(p, chart.normal), simd_dot(q, chart.normal), simd_dot(r, chart.normal)) - chart.level
                Self.raster(a + corner, b + corner, c + corner, page.width, page.height) { x, y, i, j, k in
                    let height: Float = simd_dot(levels, SIMD3<Float>(i, j, k)) / Self.step
                    page.heights[y * page.width + x] = Int16(max(-32000, min(32000, height)))
                    let row = y / size - chart.y
                    normals[row * chart.width + x / size - chart.x] += smooth[Int(t)]
                }
            }
            var tiles: [Tile] = []
            for ty in 0..<chart.height {
                for tx in 0..<chart.width where normals[ty * chart.width + tx] != .zero {
                    let (left, top) = ((chart.x + tx) * size, (chart.y + ty) * size)
                    // The pixel nearest to the middle stands for all.
                    var (best, spot) = (Int.max, (0, 0))
                    for y in top..<top + size {
                        for x in left..<left + size where page.heights[y * page.width + x] != Self.empty {
                            let (dx, dy) = (2 * (x - left) + 1 - size, 2 * (y - top) + 1 - size)
                            if dx * dx + dy * dy < best { (best, spot) = (dx * dx + dy * dy, (x, y)) }
                        }
                    }
                    tiles.append(Tile(chart: Int32(number), page: Int32(chart.page), x: Int32(chart.x + tx), y: Int32(chart.y + ty),
                                      place: point(chart, spot.0, spot.1, height: page.heights[spot.1 * page.width + spot.0]),
                                      normal: unit(normals[ty * chart.width + tx])))
                }
            }
            return tiles
        }
        for part in made {
            ranges.append(tiles.count..<tiles.count + part.count)
            for tile in part {
                let page = pages[Int(tile.page)]
                page.tiles[Int(tile.y) * page.width / Self.tile + Int(tile.x)] = Int32(tiles.count)
                tiles.append(tile)
            }
        }
    }

    /// The surface with its places in the pictures, 0 to 1 from the upper left corner. The triangles of each page follow each other.
    func unfolded() -> Painted {
        var result = Painted(parts: pages.map { _ in [] })
        for chart in charts {
            let (corner, page) = (corner(chart), pages[chart.page])
            var numbers: [UInt32: UInt32] = [:]
            for t in chart.triangles {
                for k in 0..<3 {
                    let name = shape.triangles[Int(t)][k]
                    if numbers[name] == nil {
                        let p = shape.vertices[Int(name)]
                        let flat = SIMD2<Float>(simd_dot(p, chart.u), simd_dot(p, chart.v)) - chart.low
                        let at = flat / texel + corner
                        numbers[name] = UInt32(result.vertices.count)
                        result.vertices.append(p)
                        result.spots.append(at / SIMD2(Float(page.width), Float(page.height)))
                    }
                    result.parts[chart.page].append(numbers[name]!)
                }
            }
        }
        return result
    }
}

/// A surface with a picture on it.
struct Painted: Equatable {
    var vertices: [SIMD3<Float>] = []
    var spots: [SIMD2<Float>] = []
    /// The corners of the triangles of each picture.
    var parts: [[UInt32]] = []
}
