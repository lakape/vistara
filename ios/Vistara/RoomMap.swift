import Foundation
import RoomPlan
import simd

/// A wall, opening or floor as RoomPlan measures it: a rectangle around the centre, x along it and y up.
struct Surface {
    var id = UUID()
    var parent: UUID?
    var kind = Scan.Opening.Kind.passage
    var transform: simd_float4x4
    var size: SIMD3<Float>
    /// In the coordinates of the surface.
    var corners: [SIMD3<Float>] = []

    var center: SIMD3<Float> { point(.zero) }

    func point(_ local: SIMD3<Float>) -> SIMD3<Float> {
        let p = transform * SIMD4(local, 1)
        return SIMD3(p.x, p.y, p.z)
    }
}

/// Hundredths of a millimetre are far below what is measured, and keep the file readable.
func rounded(_ value: Float) -> Double { (Double(value) * 1e5).rounded() / 1e5 }
func rounded(_ v: SIMD3<Float>) -> SIMD3<Double> { SIMD3(rounded(v.x), rounded(v.y), rounded(v.z)) }
func turn(of transform: simd_float4x4) -> SIMD4<Double> {
    let q = simd_quatf(transform).normalized.vector
    return SIMD4(rounded(q.x), rounded(q.y), rounded(q.z), rounded(q.w))
}

private func plan(_ p: SIMD3<Float>) -> SIMD2<Double> { SIMD2(rounded(p.x), rounded(p.z)) }

extension Scan.Room {
    /// Nil if there is too little to form a room.
    init?(id: UUID, name: String, floor: Surface?, walls: [Surface], openings: [Surface]) {
        let walls = walls.filter { $0.size.x > 0.05 && $0.size.y > 0.05 }
        guard !walls.isEmpty else { return nil }
        let bottom = walls.map { $0.center.y - $0.size.y / 2 }.min()!
        let top = walls.map { $0.center.y + $0.size.y / 2 }.max()!
        let level = floor?.center.y ?? bottom
        let height = top - level

        var sides = walls.map { wall in
            Scan.Wall(start: plan(wall.point([-wall.size.x / 2, 0, 0])), end: plan(wall.point([wall.size.x / 2, 0, 0])))
        }
        guard let corners = floorCorners(floor, walls: sides) else { return nil }

        // Every wall runs around the room in the order of the floor, with the room on the same side.
        for i in sides.indices {
            let along = simd_normalize(sides[i].end - sides[i].start)
            let inward = SIMD2(-along.y, along.x) * 0.1
            let middle = (sides[i].start + sides[i].end) / 2
            if !contains(corners, middle + inward), contains(corners, middle - inward) {
                (sides[i].start, sides[i].end) = (sides[i].end, sides[i].start)
            }
        }

        for opening in openings {
            let center = plan(opening.center)
            let parent = walls.firstIndex { $0.id == opening.parent } ?? sides.indices
                .map { ($0, distance(center, to: sides[$0])) }
                .filter { $0.1 < 0.3 }.min { $0.1 < $1.1 }?.0
            guard let parent else { continue }
            let wall = sides[parent]
            let width = min(rounded(opening.size.x), wall.length)
            let sill = max(0, rounded(opening.center.y - opening.size.y / 2 - level))
            let along = simd_dot(center - wall.start, simd_normalize(wall.end - wall.start))
            let fitting = min(rounded(opening.size.y), rounded(height) - sill)
            guard width > 0, fitting > 0 else { continue }
            sides[parent].openings.append(Scan.Opening(
                kind: opening.kind,
                offset: min(max(0, along - width / 2), wall.length - width),
                sill: sill, width: width, height: fitting))
        }
        for i in sides.indices { sides[i].openings.sort { $0.offset < $1.offset } }

        self.init(id: id.uuidString.lowercased(), name: name, floor: corners,
                  level: rounded(level), height: rounded(height), walls: sides)
        guard isValid else { return nil }
    }
}

/// The measured polygon, otherwise the corners of the walls, otherwise the rectangle around them.
private func floorCorners(_ floor: Surface?, walls: [Scan.Wall]) -> [SIMD2<Double>]? {
    let ends = walls.flatMap { [$0.start, $0.end] }
    let low = ends.reduce(ends[0], simd_min), high = ends.reduce(ends[0], simd_max)
    var candidates: [[SIMD2<Double>]] = []
    if let floor {
        let (x, y) = (floor.size.x / 2, floor.size.y / 2)
        candidates.append(floor.corners.map { plan(floor.point($0)) })
        candidates.append([[-x, -y, 0], [x, -y, 0], [x, y, 0], [-x, y, 0]].map { plan(floor.point($0)) })
    }
    candidates.append(loop(walls))
    candidates.append([low, [high.x, low.y], high, [low.x, high.y]])
    for var corners in candidates {
        corners = corners.enumerated().filter { i, corner in
            simd_distance(corner, corners[(i + 1) % corners.count]) > 0.01
        }.map(\.element)
        guard corners.count >= 3 else { continue }
        let area = signedArea(corners)
        let (a, b) = (corners.reduce(corners[0], simd_min), corners.reduce(corners[0], simd_max))
        // A floor far away from its walls was misread.
        guard abs(area) > 0.25, simd_distance(a, low) < 1, simd_distance(b, high) < 1 else { continue }
        return area > 0 ? corners : corners.reversed()
    }
    return nil
}

/// Goes from wall to wall by the nearest free end.
private func loop(_ walls: [Scan.Wall]) -> [SIMD2<Double>] {
    var rest = walls
    let first = rest.removeFirst()
    var corners = [first.start]
    var at = first.end
    while let next = rest.indices.min(by: { gap(at, rest[$0]) < gap(at, rest[$1]) }) {
        let wall = rest.remove(at: next)
        let forward = simd_distance(at, wall.start) <= simd_distance(at, wall.end)
        corners.append((at + (forward ? wall.start : wall.end)) / 2)
        at = forward ? wall.end : wall.start
    }
    if simd_distance(at, corners[0]) > 0.3 { corners.append(at) }
    return corners
}

private func gap(_ p: SIMD2<Double>, _ wall: Scan.Wall) -> Double { min(simd_distance(p, wall.start), simd_distance(p, wall.end)) }

private func signedArea(_ corners: [SIMD2<Double>]) -> Double {
    corners.indices.reduce(0) { sum, i in
        let (a, b) = (corners[i], corners[(i + 1) % corners.count])
        return sum + (a.x * b.y - b.x * a.y) / 2
    }
}

private func contains(_ corners: [SIMD2<Double>], _ p: SIMD2<Double>) -> Bool {
    corners.indices.reduce(false) { inside, i in
        let (a, b) = (corners[i], corners[(i + 1) % corners.count])
        guard (a.y > p.y) != (b.y > p.y) else { return inside }
        return p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x ? !inside : inside
    }
}

private func distance(_ p: SIMD2<Double>, to wall: Scan.Wall) -> Double {
    let line = wall.end - wall.start
    let t = simd_clamp(simd_dot(p - wall.start, line) / simd_length_squared(line), 0, 1)
    return simd_distance(p, wall.start + line * t)
}

// MARK: - RoomPlan

extension Surface {
    init(_ s: CapturedRoom.Surface) {
        let kind: Scan.Opening.Kind = switch s.category {
        case .door: .door
        case .window: .window
        default: .passage
        }
        self.init(id: s.identifier, parent: s.parentIdentifier, kind: kind,
                  transform: s.transform, size: s.dimensions, corners: s.polygonCorners)
    }
}

extension Scan.Room {
    init?(_ room: CapturedRoom, name: String) {
        self.init(id: room.identifier, name: name, floor: room.floors.first.map(Surface.init),
                  walls: room.walls.map(Surface.init), openings: (room.doors + room.windows + room.openings).map(Surface.init))
    }
}

extension Scan.Furniture {
    init(_ object: CapturedRoom.Object) {
        let confidence = switch object.confidence {
        case .high: 0.9
        case .medium: 0.6
        case .low: 0.3
        @unknown default: 0.3
        }
        let category = switch object.category {
        case .storage: "storage"
        case .refrigerator: "refrigerator"
        case .stove: "stove"
        case .bed: "bed"
        case .sink: "sink"
        case .washerDryer: "washer"
        case .toilet: "toilet"
        case .bathtub: "bathtub"
        case .oven: "oven"
        case .dishwasher: "dishwasher"
        case .table: "table"
        case .sofa: "sofa"
        case .chair: "chair"
        case .fireplace: "fireplace"
        case .television: "television"
        case .stairs: "stairs"
        @unknown default: "unknown"
        }
        self.init(id: object.identifier.uuidString.lowercased(), category: category,
                  position: rounded(SIMD3(object.transform.columns.3.x, object.transform.columns.3.y, object.transform.columns.3.z)),
                  rotation: turn(of: object.transform), size: rounded(simd_max(object.dimensions, SIMD3(repeating: 0.01))),
                  confidence: confidence)
    }
}
