import Foundation
import simd

/// Merges the depth pictures of a scan into one surface, like photos/src/Volume.cs: a grid holds how far each place is from the surface,
/// as the mean of all pictures (Curless and Levoy 1996). Only blocks near a surface exist, so memory grows with the surface and not with the home.
final class Volume {
    private static let side = 8
    private static let size = 512
    private static let unknown = Int16.min
    /// Beyond that the sensor only guesses.
    private static let farthest: Float = 5.5

    private let edge: Float
    private let index: [Cell: Int32]
    private let places: [Cell]
    /// From -32000 behind the surface to 32000 in front of it.
    private let values: Store<Int16>

    /// `below` is the surface the phone built while it scanned. It counts where the pictures say too little.
    static func merge(_ pictures: [(eye: Eye, depth: DepthPicture)], below: Surroundings?, cell: Float, _ work: Work, until: (Double, Double)) throws -> Shape {
        work.step(to: until.0)
        let volume = try Volume(pictures, below, cell, work)
        work.step(to: until.1)
        return try volume.surface(work)
    }

    private init(_ pictures: [(eye: Eye, depth: DepthPicture)], _ below: Surroundings?, _ edge: Float, _ work: Work) throws {
        self.edge = edge
        let (side, block, band) = (Self.side, Float(Self.side) * edge, edge * 3)
        let usual = Self.usual(pictures.map(\.depth))
        // A picture from z metres away counts 1 / z², and less if it sees the surface from the side.
        let least = 1 / (usual * usual * 6.25)
        let facing = try work.map(pictures.count) { Self.facing(pictures[$0].eye, pictures[$0].depth, far: min(usual * 4, Self.farthest)) }

        let touched = try work.map(pictures.count) { i -> Set<Cell> in
            let ((eye, depth), sure) = (pictures[i], facing[i])
            var touched = Set<Cell>()
            for y in stride(from: 1, to: depth.height, by: 3) {
                for x in stride(from: 1, to: depth.width, by: 3) where sure[y * depth.width + x] > 0 {
                    let d = Float(depth.values[y * depth.width + x]) / 1000
                    let (u, v) = ((Float(x) + 0.5) / Float(depth.width), (Float(y) + 0.5) / Float(depth.height))
                    let ray = eye.point(u, v, 1) - eye.place
                    for step in -1...1 { touched.insert(Vistara.cell(eye.place + ray * (d + Float(step) * band), block)) }
                }
            }
            return touched
        }
        var index: [Cell: Int32] = [:]
        for one in touched { for at in one { index[at] = 0 } }
        var pairs: [(key: Cell, value: Int32)] = []
        if let below {
            for t in below.shape.triangles.indices {
                let (a, b, c) = below.shape.corners(t)
                cells(simd_min(a, simd_min(b, c)) - band, simd_max(a, simd_max(b, c)) + band, block) {
                    pairs.append(($0, Int32(t)))
                    index[$0] = 0
                }
            }
        }
        let under = Buckets(pairs)
        pairs = []
        let places = index.keys.sorted { ($0.z, $0.y, $0.x) < ($1.z, $1.y, $1.x) }
        for (i, place) in places.enumerated() { index[place] = Int32(i) }
        let values = Store(Self.unknown, count: places.count * Self.size)
        (self.index, self.places, self.values) = (index, places, values)

        try work.each(places.count) { i in
            let corner = SIMD3<Float>(places[i]) * block
            let (middle, radius) = (corner + block / 2, block * 0.87)
            var sum = [Float](repeating: 0, count: Self.size)
            var weight = [Float](repeating: 0, count: Self.size)
            for n in pictures.indices where pictures[n].eye.reaches(middle, radius) {
                let (eye, depth) = pictures[n]
                guard simd_distance(eye.place, middle) < Self.farthest * 1.4 + radius else { continue }
                Self.add(eye, depth, facing[n], corner: corner, edge: edge, band: band, &sum, &weight)
            }
            let near = under[places[i]]
            for k in 0..<Self.size {
                if let below, !near.isEmpty, weight[k] < 3 * least {
                    let step = SIMD3<Float>(Float(k % side), Float(k / side % side), Float(k / side / side))
                    let place = corner + step * edge
                    let distance = below.apart(place, near, within: band)
                    if abs(distance) < band {
                        sum[k] += least * distance / band
                        weight[k] += least
                    }
                }
                if weight[k] >= least { values[i * Self.size + k] = Int16(max(-1, min(1, sum[k] / weight[k])) * 32000) }
            }
        }
    }

    /// The median depth, in metres.
    private static func usual(_ pictures: [DepthPicture]) -> Float {
        var some: [UInt16] = []
        for picture in pictures {
            for i in stride(from: 0, to: picture.values.count, by: 97) where picture.values[i] > 0 { some.append(picture.values[i]) }
        }
        some.sort()
        return some.isEmpty ? 2 : Float(some[some.count / 2]) / 1000
    }

    /// 255 where the surface faces the camera, less where it is seen from the side.
    /// 0 for what does not count: where the depth jumps, as those pixels lie on neither side, and what is too far away.
    private static func facing(_ eye: Eye, _ picture: DepthPicture, far: Float) -> Store<UInt8> {
        let (width, height, depth) = (picture.width, picture.height, picture.values.at)
        let result = Store<UInt8>(0, count: width * height)
        let step = 1 / (eye.focal * SIMD2(Float(width), Float(height)))
        for y in 0..<height {
            for x in 0..<width {
                let i = y * width + x
                let d = Float(depth[i])
                guard d > 0, d < far * 1000 else { continue }
                let l = x > 0 ? Float(depth[i - 1]) : d, r = x + 1 < width ? Float(depth[i + 1]) : d
                let t = y > 0 ? Float(depth[i - width]) : d, b = y + 1 < height ? Float(depth[i + width]) : d
                let jump = max(abs(l - d), abs(r - d), abs(t - d), abs(b - d))
                guard jump < d * 0.08 else { continue }
                let u: Float = (Float(x) + 0.5) / Float(width) - eye.center.x
                let v: Float = (Float(y) + 0.5) / Float(height) - eye.center.y
                let ray = SIMD3<Float>(u / eye.focal.x, v / eye.focal.y, 1)
                let across: SIMD3<Float> = ray * (r - l) + SIMD3<Float>(2 * d * step.x, 0, 0)
                let along: SIMD3<Float> = ray * (b - t) + SIMD3<Float>(0, 2 * d * step.y, 0)
                let normal = simd_cross(across, along)
                let share: Float = abs(simd_dot(normal, ray)) / (simd_length(normal) * simd_length(ray))
                result[i] = UInt8(max(1, min(255, share * 255)))
            }
        }
        return result
    }

    private static func add(_ eye: Eye, _ picture: DepthPicture, _ facing: Store<UInt8>, corner: SIMD3<Float>, edge: Float, band: Float,
                            _ sum: inout [Float], _ weight: inout [Float]) {
        let (depth, sure, width, height) = (picture.values.at, facing.at, picture.width, picture.height)
        let first = eye.local(corner - eye.place)
        let ways = [SIMD3<Float>(edge, 0, 0), [0, edge, 0], [0, 0, edge]].map(eye.local)
        let (wayX, wayY, wayZ) = (ways[0], ways[1], ways[2])
        let (wide, high) = (Float(width), Float(height))
        let (fx, fy, cx, cy) = (eye.focal.x * wide, eye.focal.y * high, eye.center.x * wide - 0.5, eye.center.y * high - 0.5)
        sum.withUnsafeMutableBufferPointer { sum in
            weight.withUnsafeMutableBufferPointer { weight in
                for z in 0..<side {
                    for y in 0..<side {
                        var p = first + wayZ * Float(z) + wayY * Float(y) - wayX
                        for x in 0..<side {
                            p += wayX
                            guard p.z > 0.05 else { continue }
                            let (u, v) = (cx + fx * p.x / p.z, cy - fy * p.y / p.z)
                            guard u > -0.5, v > -0.5, u < wide - 0.51, v < high - 0.51 else { continue }
                            let near = Int(v + 0.5) * width + Int(u + 0.5)
                            guard sure[near] > 0 else { continue }
                            var d = Float(depth[near])
                            let (x0, y0) = (Int(max(u, 0)), Int(max(v, 0)))
                            if x0 + 1 < width, y0 + 1 < height {
                                let i = y0 * width + x0
                                if sure[i] > 0, sure[i + 1] > 0, sure[i + width] > 0, sure[i + width + 1] > 0 {
                                    let (s, t) = (max(u, 0) - Float(x0), max(v, 0) - Float(y0))
                                    let (a, b) = (Float(depth[i]), Float(depth[i + 1]))
                                    let (c, e) = (Float(depth[i + width]), Float(depth[i + width + 1]))
                                    let (above, below) = (a + (b - a) * s, c + (e - c) * s)
                                    d = above + (below - above) * t
                                }
                            }
                            d /= 1000
                            // Along the ray, not along the axis: otherwise walls at the edge of a photo get too thick.
                            let distance = (d - p.z) * simd_length(p) / p.z
                            guard distance >= -band else { continue }
                            let w = Float(sure[near]) / (255 * d * d)
                            let k = (z * side + y) * side + x
                            sum[k] += w * min(1, distance / band)
                            weight[k] += w
                        }
                    }
                }
            }
        }
    }

    // MARK: Surface

    /// A block with one more row on each side.
    private static let wide = side + 2
    private static func at(_ x: Int, _ y: Int, _ z: Int) -> Int {
        let row = (z + 1) * wide + y + 1
        return row * wide + x + 1
    }
    /// Where a cell is in its own block, also if it is counted from another one.
    private static func inside(_ x: Int, _ y: Int, _ z: Int) -> Int {
        let row = (z & 7) * side + (y & 7)
        return row * side + (x & 7)
    }

    private func around(_ block: Int) -> [Int16] {
        let side = Self.side
        var blocks = [Int](repeating: -1, count: 27)
        for i in 0..<27 {
            let way = Cell(Int32(i % 3), Int32(i / 3 % 3), Int32(i / 9)) &- 1
            if let other = index[places[block] &+ way] { blocks[i] = Int(other) }
        }
        var result = [Int16](repeating: Self.unknown, count: Self.wide * Self.wide * Self.wide)
        for z in -1...side {
            for y in -1...side {
                for x in -1...side {
                    let row = ((z >> 3) + 1) * 3 + (y >> 3) + 1
                    let other = blocks[row * 3 + (x >> 3) + 1]
                    if other >= 0 { result[Self.at(x, y, z)] = values[other * Self.size + Self.inside(x, y, z)] }
                }
            }
        }
        return result
    }

    /// One vertex per cell that the surface crosses, one square per edge that it crosses (surface nets).
    private func surface(_ work: Work) throws -> Shape {
        let (side, size, unknown) = (Self.side, Self.size, Self.unknown)
        let edges = (0..<12).map { e -> (Int, Int, SIMD3<Float>, SIMD3<Float>) in
            let (axis, u, v) = (e / 4, e & 1, e >> 1 & 1)
            let a = axis == 0 ? (0, u, v) : axis == 1 ? (u, 0, v) : (u, v, 0)
            let b = axis == 0 ? (1, u, v) : axis == 1 ? (u, 1, v) : (u, v, 1)
            return (Self.at(a.0, a.1, a.2) - Self.at(0, 0, 0), Self.at(b.0, b.1, b.2) - Self.at(0, 0, 0),
                    [Float(a.0), Float(a.1), Float(a.2)], [Float(b.0), Float(b.1), Float(b.2)])
        }
        let numbers = Store<Int16>(-1, count: places.count * size)
        let vertices = try work.map(places.count) { block -> [SIMD3<Float>] in
            let values = around(block)
            var made: [SIMD3<Float>] = []
            let origin = SIMD3<Float>(places[block]) * Float(side)
            for i in 0..<size {
                let (x, y, z) = (i % side, i / side % side, i / side / side)
                let here = Self.at(x, y, z)
                var (sum, crossings, whole) = (SIMD3<Float>.zero, Float(0), true)
                for (a, b, from, to) in edges {
                    let (p, q) = (values[here + a], values[here + b])
                    if p == unknown || q == unknown {
                        whole = false
                        break
                    }
                    if (p > 0) != (q > 0) {
                        sum += from + (to - from) * (Float(p) / (Float(p) - Float(q)))
                        crossings += 1
                    }
                }
                guard whole, crossings > 0 else { continue }
                numbers[block * size + i] = Int16(made.count)
                let spot = origin + SIMD3<Float>(Float(x), Float(y), Float(z)) + sum / crossings
                made.append(spot * edge)
            }
            return made
        }
        var starts = [0]
        for made in vertices { starts.append(starts.last! + made.count) }

        let triangles = try work.map(places.count) { block -> [SIMD3<UInt32>] in
            let values = around(block)
            var made: [SIMD3<UInt32>] = []
            func vertex(_ x: Int, _ y: Int, _ z: Int) -> UInt32? {
                var other = block
                if x < 0 || y < 0 || z < 0 {
                    guard let found = index[places[block] &+ Cell(Int32(x >> 3), Int32(y >> 3), Int32(z >> 3))] else { return nil }
                    other = Int(found)
                }
                let number = numbers[other * size + Self.inside(x, y, z)]
                return number < 0 ? nil : UInt32(starts[other] + Int(number))
            }
            func square(_ flip: Bool, _ a: UInt32?, _ b: UInt32?, _ c: UInt32?, _ d: UInt32?) {
                guard let a, let b, let c, let d else { return }
                made += flip ? [[a, c, b], [a, d, c]] : [[a, b, c], [a, c, d]]
            }
            for z in 0..<side {
                for y in 0..<side {
                    for x in 0..<side {
                        let value = values[Self.at(x, y, z)]
                        guard value != unknown else { continue }
                        let front = value > 0
                        func crosses(_ next: Int16) -> Bool { next != unknown && (next > 0) != front }
                        if crosses(values[Self.at(x + 1, y, z)]) { square(front, vertex(x, y - 1, z - 1), vertex(x, y, z - 1), vertex(x, y, z), vertex(x, y - 1, z)) }
                        if crosses(values[Self.at(x, y + 1, z)]) { square(front, vertex(x - 1, y, z - 1), vertex(x - 1, y, z), vertex(x, y, z), vertex(x, y, z - 1)) }
                        if crosses(values[Self.at(x, y, z + 1)]) { square(front, vertex(x - 1, y - 1, z), vertex(x, y - 1, z), vertex(x, y, z), vertex(x - 1, y, z)) }
                    }
                }
            }
            return made
        }
        return Self.large(Shape(vertices: Array(vertices.joined()), triangles: Array(triangles.joined())), least: 64 * edge * edge)
    }

    /// Leaves out connected pieces with less than this area.
    private static func large(_ shape: Shape, least: Float) -> Shape {
        let parent = Store<Int32>(0, count: shape.vertices.count)
        for i in 0..<parent.count { parent[i] = Int32(i) }
        func root(_ i: UInt32) -> Int {
            var i = Int(i)
            while Int(parent[i]) != i {
                parent[i] = parent[Int(parent[i])]
                i = Int(parent[i])
            }
            return i
        }
        for t in shape.triangles {
            parent[root(t.x)] = Int32(root(t.y))
            parent[root(t.x)] = Int32(root(t.z))
        }
        var areas = [Float](repeating: 0, count: shape.vertices.count)
        for t in shape.triangles.indices { areas[root(shape.triangles[t].x)] += simd_length(shape.normal(t)) / 2 }
        return Shape(vertices: shape.vertices, triangles: shape.triangles.filter { areas[root($0.x)] >= least }).packed()
    }
}

/// The surface of the phone, to find what is near a place.
struct Surroundings {
    private static let side: Float = 0.1
    let shape: Shape
    private let boxes: Buckets<Cell>

    init(_ shape: Shape) {
        self.shape = shape
        var pairs: [(key: Cell, value: Int32)] = []
        for t in shape.triangles.indices {
            let (a, b, c) = shape.corners(t)
            cells(simd_min(a, simd_min(b, c)), simd_max(a, simd_max(b, c)), Self.side) { pairs.append(($0, Int32(t))) }
        }
        boxes = Buckets(pairs)
    }

    /// How far a depth picture lies from the surface, as the median of some of its pixels. A place the phone corrected later would double the walls.
    func apart(_ eye: Eye, _ picture: DepthPicture) -> Float {
        var far: [Float] = []
        for i in stride(from: 0, to: picture.values.count, by: 211) where picture.values[i] > 0 {
            let u: Float = (Float(i % picture.width) + 0.5) / Float(picture.width)
            let v: Float = (Float(i / picture.width) + 0.5) / Float(picture.height)
            far.append(distance(eye.point(u, v, Float(picture.values[i]) / 1000)))
        }
        far.sort()
        return far.isEmpty ? .infinity : far[far.count / 2]
    }

    /// At most 10 cm.
    private func distance(_ p: SIMD3<Float>) -> Float {
        var best = Self.side * Self.side
        cells(p - Self.side, p + Self.side, Self.side) { at in
            for t in boxes[at] {
                let (a, b, c) = shape.corners(Int(t))
                best = min(best, simd_distance_squared(p, Self.nearest(p, a, b, c)))
            }
        }
        return best.squareRoot()
    }

    /// How far a place is from the nearest of these triangles, below 0 behind it. Infinite beside the border of the surface, which would grow otherwise.
    func apart(_ p: SIMD3<Float>, _ triangles: ArraySlice<Int32>, within: Float) -> Float {
        var (best, side) = (within * within, Float.infinity)
        for t in triangles {
            let (a, b, c) = shape.corners(Int(t))
            let (low, high) = (simd_min(a, simd_min(b, c)), simd_max(a, simd_max(b, c)))
            guard simd_distance_squared(p, simd_clamp(p, low, high)) <= best * 1.0001 else { continue }
            let way = p - Self.nearest(p, a, b, c)
            let far = simd_length_squared(way)
            // Around a corner of a box, 3 sides are equally near and none lies straight below.
            guard far <= best * 1.0001 else { continue }
            let up = simd_dot(way, unit(simd_cross(b - a, c - a)))
            if far < best * 0.9999 || !side.isFinite || abs(up) > abs(side) { (best, side) = (far, up) }
        }
        // On the surface itself only the rounding would say which way it is.
        if side.isFinite, best < 1e-8 { return side }
        return !side.isFinite || abs(side) < 0.5 * best.squareRoot() ? .infinity : side < 0 ? -best.squareRoot() : best.squareRoot()
    }

    /// The place on a triangle that is nearest to p (Ericson 2005).
    private static func nearest(_ p: SIMD3<Float>, _ a: SIMD3<Float>, _ b: SIMD3<Float>, _ c: SIMD3<Float>) -> SIMD3<Float> {
        let (ab, ac, ap) = (b - a, c - a, p - a)
        let (d1, d2) = (simd_dot(ab, ap), simd_dot(ac, ap))
        if d1 <= 0, d2 <= 0 { return a }
        let (d3, d4) = (simd_dot(ab, p - b), simd_dot(ac, p - b))
        if d3 >= 0, d4 <= d3 { return b }
        let vc = d1 * d4 - d3 * d2
        if vc <= 0, d1 >= 0, d3 <= 0 { return a + ab * (d1 / (d1 - d3)) }
        let (d5, d6) = (simd_dot(ab, p - c), simd_dot(ac, p - c))
        if d6 >= 0, d5 <= d6 { return c }
        let vb = d5 * d2 - d1 * d6
        if vb <= 0, d2 >= 0, d6 <= 0 { return a + ac * (d2 / (d2 - d6)) }
        let va = d3 * d6 - d5 * d4
        if va <= 0, d4 - d3 >= 0, d5 - d6 >= 0 {
            let share: Float = (d4 - d3) / (d4 - d3 + d5 - d6)
            return b + (c - b) * share
        }
        let sum = va + vb + vc
        guard sum > 0 else { return a }
        let (s, t) = (vb / sum, vc / sum)
        return a + ab * s + ac * t
    }
}
