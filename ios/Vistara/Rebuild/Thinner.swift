import Foundation
import simd

/// Takes triangles away where they are missed least: an edge shrinks to a point, and the quadrics of Garland and Heckbert say what that costs.
/// Works on boxes of the surface at the same time. What lies between two boxes stays, and goes in a second round with other boxes.
enum Thinner {
    private static let box: Float = 1.3
    /// The boxes of the rounds, moved by a part of their size. Not by 0: the first floor of a scan often lies there.
    private static let shifts: [Float] = [0.31, 0.77]

    /// `cell` is that of the volume the surface comes from, `error` how far it may move, in metres. More only if there are still too many triangles.
    static func thin(_ shape: Shape, cell: Float, error: Float, most: Int, _ work: Work, until: (Double, Double)) throws -> Shape {
        work.step(to: until.0)
        var shape = try pass(shape, cell, error, shifts[0], work)
        work.step(to: until.1)
        shape = try pass(shape, cell, error, shifts[1], work)
        var error = error
        while shape.triangles.count > most, error < 0.1 {
            error *= 1.5
            for shift in shifts { shape = try pass(shape, cell, error, shift, work) }
        }
        return shape
    }

    private static func pass(_ shape: Shape, _ cell: Float, _ error: Float, _ shift: Float, _ work: Work) throws -> Shape {
        var pairs: [(key: Cell, value: Int32)] = []
        pairs.reserveCapacity(shape.triangles.count)
        for t in shape.triangles.indices {
            let (a, b, c) = shape.corners(t)
            pairs.append((Vistara.cell((a + b + c) / 3 + shift * box, box), Int32(t)))
        }
        let boxes = Buckets(pairs)
        pairs = []
        let ranges = Array(boxes.places.values)
        // The box of every vertex, or -2 if several have it.
        let owner = Store<Int32>(-1, count: shape.vertices.count)
        for (number, range) in ranges.enumerated() {
            for t in boxes.values[range] {
                let corners = shape.triangles[Int(t)]
                for k in 0..<3 {
                    let v = Int(corners[k])
                    owner[v] = owner[v] == -1 || owner[v] == Int32(number) ? Int32(number) : -2
                }
            }
        }
        let vertices = Store(SIMD3<Float>.zero, count: shape.vertices.count)
        for i in shape.vertices.indices { vertices[i] = shape.vertices[i] }
        let triangles = try work.map(ranges.count) { number -> [SIMD3<UInt32>] in
            var part = Part(boxes.values[ranges[number]], of: shape, owner, tiny: Double(cell * cell) * 0.3)
            part.thin(error)
            for (i, name) in part.names.enumerated() where !part.isFixed[i] { vertices[Int(name)] = part.origin + SIMD3<Float>(part.vertices[i]) }
            return part.triangles.map { [part.names[Int($0.x)], part.names[Int($0.y)], part.names[Int($0.z)]] }
        }
        return Shape(vertices: Array(UnsafeBufferPointer(start: vertices.at, count: vertices.count)), triangles: Array(triangles.joined())).packed()
    }

    /// The squared distances to planes, each with the area it stands for.
    private struct Quadric {
        var (xx, xy, xz, xw, yy, yz, yw, zz, zw, ww, area) = (0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0)

        init() {}

        init(_ n: SIMD3<Double>, through p: SIMD3<Double>, area: Double) {
            let d = -simd_dot(n, p)
            (xx, xy, xz, xw) = (n.x * n.x * area, n.x * n.y * area, n.x * n.z * area, n.x * d * area)
            (yy, yz, yw) = (n.y * n.y * area, n.y * n.z * area, n.y * d * area)
            (zz, zw, ww, self.area) = (n.z * n.z * area, n.z * d * area, d * d * area, area)
        }

        static func += (a: inout Quadric, b: Quadric) {
            a.xx += b.xx; a.xy += b.xy; a.xz += b.xz; a.xw += b.xw; a.yy += b.yy; a.yz += b.yz
            a.yw += b.yw; a.zz += b.zz; a.zw += b.zw; a.ww += b.ww; a.area += b.area
        }

        /// The mean squared distance. A bump of the size of a hand also counts in the middle of a large wall.
        func cost(_ p: SIMD3<Double>) -> Double {
            let a: Double = xx * p.x + 2 * (xy * p.y + xz * p.z + xw)
            let b: Double = yy * p.y + 2 * (yz * p.z + yw)
            let c: Double = zz * p.z + 2 * zw
            let sum: Double = a * p.x + b * p.y + c * p.z + ww
            return max(0, sum) / max(min(area, 0.02), 1e-9)
        }

        /// The place with the least cost. Nil on a plane or along an edge, where many are equally good.
        var best: SIMD3<Double>? {
            let a: Double = yy * zz - yz * yz, b: Double = xz * yz - xy * zz, c: Double = xy * yz - xz * yy
            let det: Double = xx * a + xy * b + xz * c
            guard det > 1e-3 * area * area * area else { return nil }
            let d: Double = xx * zz - xz * xz, e: Double = xy * xz - xx * yz, f: Double = xx * yy - xy * xy
            let x: Double = a * xw + b * yw + c * zw
            let y: Double = b * xw + d * yw + e * zw
            let z: Double = c * xw + e * yw + f * zw
            return SIMD3<Double>(x, y, z) / -det
        }
    }

    /// One box. Its numbers are its own.
    private struct Part {
        let origin: SIMD3<Float>
        var names: [UInt32] = []
        var vertices: [SIMD3<Double>] = []
        var triangles: [SIMD3<Int32>] = []
        /// Belongs to other boxes too.
        var isFixed: [Bool] = []
        private var isBorder: [Bool] = []
        private var quadrics: [Quadric] = []
        /// Where the surface looks at each triangle, from all that lies around it.
        private var looks: [SIMD3<Double>] = []
        /// Twice the area of a triangle that is too small to look anywhere.
        private let tiny: Double
        private var gone: [Bool] = []
        /// Changed in this round.
        private var dirty: [Bool] = []
        /// The triangles around each vertex.
        private var around: [Range<Int>] = []
        private var refs: [Int32] = []

        init(_ part: ArraySlice<Int32>, of shape: Shape, _ owner: Store<Int32>, tiny: Double) {
            self.tiny = tiny
            origin = shape.vertices[Int(shape.triangles[Int(part.first!)].x)]
            var numbers: [UInt32: Int32] = [:]
            for t in part {
                let corners = shape.triangles[Int(t)]
                var mine = SIMD3<Int32>()
                for k in 0..<3 {
                    let name = corners[k]
                    if let known = numbers[name] { mine[k] = known } else {
                        mine[k] = Int32(names.count)
                        numbers[name] = mine[k]
                        names.append(name)
                        vertices.append(SIMD3<Double>(shape.vertices[Int(name)] - origin))
                        isFixed.append(owner[Int(name)] == -2)
                    }
                }
                triangles.append(mine)
            }
        }

        private func normal(_ t: SIMD3<Int32>) -> SIMD3<Double> {
            let a = vertices[Int(t.x)]
            return simd_cross(vertices[Int(t.y)] - a, vertices[Int(t.z)] - a)
        }

        mutating func thin(_ error: Float) {
            quadrics = [Quadric](repeating: Quadric(), count: vertices.count)
            isBorder = [Bool](repeating: false, count: vertices.count)
            var open: [SIMD2<Int32>: Int] = [:]
            var normals = [SIMD3<Double>](repeating: .zero, count: vertices.count)
            for (i, t) in triangles.enumerated() {
                let n = normal(t)
                for k in 0..<3 { normals[Int(t[k])] += n }
                let length = simd_length(n)
                for k in 0..<3 {
                    if length > 0 { quadrics[Int(t[k])] += Quadric(n / length, through: vertices[Int(t.x)], area: length / 2) }
                    let (a, b) = (t[k], t[(k + 1) % 3])
                    let key = SIMD2(min(a, b), max(a, b))
                    open[key] = open[key] == nil ? i : -1
                }
            }
            looks = triangles.map { t in
                let sum: SIMD3<Double> = normals[Int(t.x)] + normals[Int(t.y)] + normals[Int(t.z)]
                return sum / max(simd_length(sum), 1e-12)
            }
            // The border of the surface stays where it is, as if a wall stood on it.
            for (key, t) in open where t >= 0 {
                let (a, b) = (Int(key.x), Int(key.y))
                let along = vertices[b] - vertices[a]
                let wall = simd_cross(along, normal(triangles[t]))
                guard simd_length(wall) > 0 else { continue }
                let quadric = Quadric(simd_normalize(wall), through: vertices[a], area: simd_length_squared(along))
                for v in [a, b] {
                    quadrics[v] += quadric
                    isBorder[v] = true
                }
            }
            open = [:]
            let most = Double(error) * Double(error)
            // The cheapest first. A triangle beside one that has changed waits for the next round.
            for share in [0.003, 0.03, 0.1, 0.3, 1] {
                var before = Int.max
                while triangles.count < before - before / 20 {
                    before = triangles.count
                    gather()
                    for t in triangles.indices { shrink(t, below: most * share) }
                    cancel()
                    let left = triangles.indices.filter { !gone[$0] }
                    (triangles, looks) = (left.map { triangles[$0] }, left.map { looks[$0] })
                }
            }
        }

        private mutating func gather() {
            gone = [Bool](repeating: false, count: triangles.count)
            dirty = gone
            var counts = [Int](repeating: 0, count: vertices.count + 1)
            for t in triangles { for k in 0..<3 { counts[Int(t[k]) + 1] += 1 } }
            for i in 1..<counts.count { counts[i] += counts[i - 1] }
            around = vertices.indices.map { counts[$0]..<counts[$0 + 1] }
            refs = [Int32](repeating: 0, count: triangles.count * 3)
            for (i, t) in triangles.enumerated() {
                for k in 0..<3 {
                    refs[counts[Int(t[k])]] = Int32(i)
                    counts[Int(t[k])] += 1
                }
            }
        }

        private mutating func shrink(_ t: Int, below most: Double) {
            guard !gone[t], !dirty[t] else { return }
            for k in 0..<3 {
                var (a, b) = (Int(triangles[t][k]), Int(triangles[t][(k + 1) % 3]))
                if isFixed[b] || isBorder[b] && !isFixed[a] { (a, b) = (b, a) }
                // Only what is on a border can move onto one, and two fixed ends cannot meet.
                if isFixed[b] || isBorder[b] && !isBorder[a] { continue }
                var quadric = quadrics[a]
                quadric += quadrics[b]
                var place = vertices[a]
                if !isFixed[a], isBorder[a] == isBorder[b] {
                    let middle = (vertices[a] + vertices[b]) / 2
                    let reach = simd_distance(vertices[a], vertices[b])
                    let choices = [quadric.best.flatMap { simd_distance($0, middle) < reach ? $0 : nil }, middle, vertices[a], vertices[b]].compactMap { $0 }
                    place = choices.min { quadric.cost($0) < quadric.cost($1) }!
                }
                guard quadric.cost(place) < most, !(isBorder[a] && isBorder[b]) || isOutside(a, b), !turns(a, b, place), !turns(b, a, place) else { continue }
                join(b, into: a, at: place, quadric)
                return
            }
        }

        /// Two vertices on the border may only meet along it, otherwise a hole would close to a point.
        private func isOutside(_ a: Int, _ b: Int) -> Bool {
            around[a].reduce(0) { sum, i in
                let t = triangles[Int(refs[i])]
                return gone[Int(refs[i])] || Int(t.x) != b && Int(t.y) != b && Int(t.z) != b ? sum : sum + 1
            } == 1
        }

        /// Two triangles with the same corners that look opposite ways are nothing. They are left where a tiny bubble or tunnel has shrunk.
        private mutating func cancel() {
            var known: [SIMD3<Int32>: Int] = [:]
            for t in triangles.indices where !gone[t] {
                let c = triangles[t]
                let least = c.min()
                let turned: SIMD3<Int32> = c.x == least ? c : c.y == least ? [c.y, c.z, c.x] : [c.z, c.x, c.y]
                if let other = known.removeValue(forKey: [turned.x, turned.z, turned.y]) { (gone[t], gone[other]) = (true, true) } else { known[turned] = t }
            }
        }

        /// Whether a triangle around `a` would turn over or become a needle.
        private func turns(_ a: Int, _ b: Int, _ place: SIMD3<Double>) -> Bool {
            for i in around[a] where !gone[Int(refs[i])] {
                let t = triangles[Int(refs[i])]
                let k = Int(t.x) == a ? 0 : Int(t.y) == a ? 1 : 2
                let (p, q) = (Int(t[(k + 1) % 3]), Int(t[(k + 2) % 3]))
                if p == b || q == b { continue }
                func shape(_ corner: SIMD3<Double>) -> (normal: SIMD3<Double>, area: Double, needle: Double) {
                    let (u, v) = (vertices[p] - corner, vertices[q] - corner)
                    let n = simd_cross(u, v)
                    return (n, simd_length(n), simd_length(n) / max(simd_length_squared(u), simd_length_squared(v), simd_distance_squared(u, v), 1e-12))
                }
                let (now, before) = (shape(place), shape(vertices[a]))
                if now.needle < 0.01, now.needle <= before.needle { return true }
                // No triangle grows that looks away from where the surface looks: it would be a slit, or a splinter in front of the room.
                let look = looks[Int(refs[i])]
                if simd_dot(now.normal, look) < 0.1 * now.area, now.area > before.area || simd_dot(before.normal, look) >= 0.1 * before.area { return true }
                // Where the surface runs along the grid of the volume it has tiny triangles and needles that look anywhere.
                if before.needle > 0.25, before.area > tiny, simd_dot(now.normal, before.normal) < 0.3 * now.area * before.area { return true }
            }
            return false
        }

        private mutating func join(_ b: Int, into a: Int, at place: SIMD3<Double>, _ quadric: Quadric) {
            let start = refs.count
            for end in [a, b] {
                for i in around[end] {
                    let t = Int(refs[i])
                    guard !gone[t] else { continue }
                    if end == b {
                        for k in 0..<3 where Int(triangles[t][k]) == b { triangles[t][k] = Int32(a) }
                    }
                    let corners = triangles[t]
                    if corners.x == corners.y || corners.y == corners.z || corners.z == corners.x {
                        gone[t] = true
                        continue
                    }
                    dirty[t] = true
                    refs.append(Int32(t))
                }
            }
            (vertices[a], quadrics[a], around[a], around[b]) = (place, quadric, start..<refs.count, 0..<0)
            isBorder[a] = isBorder[a] || isBorder[b]
        }
    }
}
