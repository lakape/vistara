import Foundation
import simd

/// Runs a long calculation on several cores. Between its parts it looks whether it has to stop, to slow down or to wait.
final class Work: @unchecked Sendable {
    enum Stop: Error { case cancelled, memory }

    private let cores: () throws -> Int
    private let report: (Double) -> Void
    private var (from, to) = (0.0, 0.0)

    /// `cores` says how many may work right now, 0 to wait, and throws to stop. `report` gets the share that is done.
    init(cores: @escaping () throws -> Int, report: @escaping (Double) -> Void = { _ in }) { (self.cores, self.report) = (cores, report) }

    /// Begins the next step, which ends when so much of everything is done.
    func step(to next: Double) {
        (from, to) = (to, next)
        report(from)
    }

    /// Throws if the calculation has to stop.
    func check() throws { _ = try allowed() }

    private func allowed() throws -> Int {
        while true {
            let count = try cores()
            if count > 0 { return count }
            Thread.sleep(forTimeInterval: 0.5)
        }
    }

    func each(_ count: Int, _ body: (Int) -> Void) throws {
        let lock = NSLock()
        var next = 0
        while next < count {
            let cores = min(try allowed(), count - next)
            let pause = DispatchTime.now() + .milliseconds(200)
            DispatchQueue.concurrentPerform(iterations: cores) { _ in
                repeat {
                    lock.lock()
                    let mine = next
                    next += 1
                    lock.unlock()
                    guard mine < count else { return }
                    autoreleasepool { body(mine) }
                } while DispatchTime.now() < pause
            }
            report(from + (to - from) * Double(min(next, count)) / Double(count))
        }
        try check()
    }

    func map<T>(_ count: Int, _ body: (Int) -> T) throws -> [T] {
        var made = [T?](repeating: nil, count: count)
        try made.withUnsafeMutableBufferPointer { made in
            let made = made
            try each(count) { made[$0] = body($0) }
        }
        return made.map { $0! }
    }
}

/// Plain numbers in memory that several cores write to at once, each in its own place.
final class Store<T>: @unchecked Sendable {
    let at: UnsafeMutablePointer<T>
    let count: Int

    init(_ value: T, count: Int) {
        self.count = count
        at = .allocate(capacity: max(count, 1))
        at.initialize(repeating: value, count: max(count, 1))
    }

    deinit { at.deallocate() }

    subscript(_ index: Int) -> T {
        get { at[index] }
        set { at[index] = newValue }
    }
}

/// Numbers sorted into boxes, all in one piece of memory.
struct Buckets<Key: Hashable> {
    private(set) var places: [Key: Range<Int>] = [:]
    private(set) var values: [Int32] = []

    init(_ pairs: [(key: Key, value: Int32)]) {
        var counts: [Key: Int] = [:]
        for pair in pairs { counts[pair.key, default: 0] += 1 }
        var (start, next) = (0, [Key: Int](minimumCapacity: counts.count))
        for (key, count) in counts {
            places[key] = start..<start + count
            next[key] = start
            start += count
        }
        values = [Int32](repeating: 0, count: pairs.count)
        for pair in pairs {
            let at = next[pair.key]!
            values[at] = pair.value
            next[pair.key] = at + 1
        }
    }

    subscript(_ key: Key) -> ArraySlice<Int32> { places[key].map { values[$0] } ?? [] }
}

typealias Cell = SIMD3<Int32>

/// The box of this size that a place lies in.
func cell(_ place: SIMD3<Float>, _ size: Float) -> Cell { Cell((place / size).rounded(.down)) }

/// All boxes of this size between two corners.
func cells(_ low: SIMD3<Float>, _ high: SIMD3<Float>, _ size: Float, _ body: (Cell) -> Void) {
    let (a, b) = (cell(low, size), cell(high, size))
    for z in a.z...b.z { for y in a.y...b.y { for x in a.x...b.x { body([x, y, z]) } } }
}

func unit(_ v: SIMD3<Float>) -> SIMD3<Float> {
    let length = simd_length(v)
    return length > 0 ? v / length : .zero
}

/// Triangles in space. The front is where their corners run against the clock.
struct Shape {
    var vertices: [SIMD3<Float>] = []
    var triangles: [SIMD3<UInt32>] = []

    func corners(_ t: Int) -> (SIMD3<Float>, SIMD3<Float>, SIMD3<Float>) {
        let t = triangles[t]
        return (vertices[Int(t.x)], vertices[Int(t.y)], vertices[Int(t.z)])
    }

    /// As long as twice the area.
    func normal(_ t: Int) -> SIMD3<Float> {
        let (a, b, c) = corners(t)
        return simd_cross(b - a, c - a)
    }

    /// Without the vertices that no triangle uses.
    func packed() -> Shape {
        var numbers = [UInt32](repeating: .max, count: vertices.count)
        var result = Shape()
        result.triangles = triangles.map { old in
            var new = old
            for k in 0..<3 {
                if numbers[Int(old[k])] == .max {
                    numbers[Int(old[k])] = UInt32(result.vertices.count)
                    result.vertices.append(vertices[Int(old[k])])
                }
                new[k] = numbers[Int(old[k])]
            }
            return new
        }
        return result
    }
}

/// The camera of a photo, for pictures of any resolution.
struct Eye {
    let place, right, up, ahead: SIMD3<Float>
    /// Focal lengths and centre, as a share of the width and the height.
    let focal, center: SIMD2<Float>
    /// How far the picture reaches to the side, 1 m ahead.
    private let reach: SIMD2<Float>

    init(_ frame: Scan.Frame) {
        let q = SIMD4<Float>(frame.rotation)
        func turn(_ v: SIMD3<Float>) -> SIMD3<Float> {
            let way = SIMD3(q.x, q.y, q.z)
            let t = 2 * simd_cross(way, v)
            return v + q.w * t + simd_cross(way, t)
        }
        (place, right, up, ahead) = (SIMD3(frame.position), turn([1, 0, 0]), turn([0, 1, 0]), turn([0, 0, -1]))
        let size = SIMD2(Double(frame.width), Double(frame.height))
        (focal, center) = (SIMD2(frame.focal / size), SIMD2(frame.center / size))
        reach = [max(center.x, 1 - center.x) / focal.x, max(center.y, 1 - center.y) / focal.y]
    }

    /// To the right, up and ahead.
    func local(_ v: SIMD3<Float>) -> SIMD3<Float> { [simd_dot(v, right), simd_dot(v, up), simd_dot(v, ahead)] }

    /// Where a place is in the picture, 0 to 1 from its upper left corner, and its depth. It is behind the camera if that is not above 0.
    func see(_ p: SIMD3<Float>) -> SIMD3<Float> {
        let p = local(p - place)
        return [center.x + focal.x * p.x / p.z, center.y - focal.y * p.y / p.z, p.z]
    }

    /// What lies at this place of the picture.
    func point(_ u: Float, _ v: Float, _ depth: Float) -> SIMD3<Float> {
        let (x, y) = ((u - center.x) / focal.x, (center.y - v) / focal.y)
        let ray: SIMD3<Float> = ahead + right * x + up * y
        return place + ray * depth
    }

    /// Whether a ball could be in the picture.
    func reaches(_ middle: SIMD3<Float>, _ radius: Float) -> Bool {
        let p = local(middle - place)
        let (far, wide) = (p.z + radius, 2 * radius)
        return far > 0 && abs(p.x) - wide < far * reach.x && abs(p.y) - wide < far * reach.y
    }
}

/// Millimetres along the view axis, 0 is unknown.
struct DepthPicture {
    let width, height: Int
    var values: Store<UInt16>
}

/// Red, green, blue and one more, in sRGB.
struct Pixels {
    let width, height: Int
    let values: Store<SIMD4<UInt8>>
}
