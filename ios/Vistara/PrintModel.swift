import Foundation
import simd

enum PrintFormat: String, CaseIterable, Hashable, Sendable {
    case threeMf, stl

    var fileExtension: String { self == .threeMf ? "3mf" : "stl" }
}

/// How a scan is turned into a 3D printable file directly on the iPhone without the Studio.
struct PrintOptions: Equatable, Sendable {
    var format: PrintFormat = .threeMf
    /// Scale denominator, e.g. 50 for 1:50. 0 fits the longest side into `fitMillimetres`.
    var scale: Double = 0
    var fitMillimetres: Double = 180
    var includeFurniture = true
    var includeCeiling = false
    var useSurface = false
    var minWallMillimetres: Double = 1.6
    var minFloorMillimetres: Double = 2.0
}

/// One named solid in slicer coordinates: right-handed, Z up, millimetres, resting on Z = 0.
struct PrintPart: Sendable {
    let name: String
    let vertices: [SIMD3<Float>]
    let triangles: [SIMD3<UInt32>]
}

struct PrintBuild: Sendable {
    let parts: [PrintPart]
    let scale: Double
    let widthMm: Double
    let depthMm: Double
    let heightMm: Double

    var triangleCount: Int { parts.reduce(0) { $0 + $1.triangles.count } }
    var isEmpty: Bool { triangleCount == 0 }

    func data(_ format: PrintFormat) -> Data {
        format == .threeMf ? threeMfData() : stlData()
    }

    func write(to url: URL, format: PrintFormat) throws {
        try data(format).write(to: url, options: .atomic)
    }

    private func stlData() -> Data {
        var out = Data(count: 80)
        let title = Array("Vistara 3D print (mm)".utf8)
        out.replaceSubrange(0..<title.count, with: title)
        out.reserveCapacity(84 + triangleCount * 50)
        func append<T>(_ value: T) { withUnsafeBytes(of: value) { out.append(contentsOf: $0) } }
        append(UInt32(triangleCount).littleEndian)
        for part in parts {
            for tri in part.triangles {
                let a = part.vertices[Int(tri.x)]
                let b = part.vertices[Int(tri.y)]
                let c = part.vertices[Int(tri.z)]
                let cross = simd_cross(b - a, c - a)
                let len = simd_length(cross)
                let n = len > 1e-12 ? cross / len : SIMD3<Float>(0, 0, 1)
                append((n.x.bitPattern.littleEndian, n.y.bitPattern.littleEndian, n.z.bitPattern.littleEndian))
                append((a.x.bitPattern.littleEndian, a.y.bitPattern.littleEndian, a.z.bitPattern.littleEndian))
                append((b.x.bitPattern.littleEndian, b.y.bitPattern.littleEndian, b.z.bitPattern.littleEndian))
                append((c.x.bitPattern.littleEndian, c.y.bitPattern.littleEndian, c.z.bitPattern.littleEndian))
                append(UInt16(0).littleEndian)
            }
        }
        return out
    }

    private func threeMfData() -> Data {
        let contentTypes = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
          <Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml" />
        </Types>

        """
        let rels = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel" />
        </Relationships>

        """
        var xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <model unit="millimeter" xml:lang="en-US" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">
          <metadata name="Application">Vistara</metadata>
          <resources>

        """
        var ids: [Int] = []
        for (index, part) in parts.enumerated() where !part.triangles.isEmpty {
            let id = index + 1
            ids.append(id)
            xml += "    <object id=\"\(id)\" name=\"\(Self.escapeXml(part.name))\" type=\"model\">\n"
            xml += "      <mesh>\n        <vertices>\n"
            let posix = Locale(identifier: "en_US_POSIX")
            for v in part.vertices {
                xml += String(format: "          <vertex x=\"%.4f\" y=\"%.4f\" z=\"%.4f\" />\n", locale: posix, v.x, v.y, v.z)
            }
            xml += "        </vertices>\n        <triangles>\n"
            for t in part.triangles {
                xml += "          <triangle v1=\"\(t.x)\" v2=\"\(t.y)\" v3=\"\(t.z)\" />\n"
            }
            xml += "        </triangles>\n      </mesh>\n    </object>\n"
        }
        xml += "  </resources>\n  <build>\n"
        for id in ids {
            xml += "    <item objectid=\"\(id)\" />\n"
        }
        xml += "  </build>\n</model>\n"

        return SimpleZip.pack([
            ("[Content_Types].xml", Data(contentTypes.utf8)),
            ("_rels/.rels", Data(rels.utf8)),
            ("3D/3dmodel.model", Data(xml.utf8)),
        ])
    }

    private static func escapeXml(_ text: String) -> String {
        text.replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
            .replacingOccurrences(of: "\"", with: "&quot;")
            .replacingOccurrences(of: "'", with: "&apos;")
    }
}

/// Builds watertight, 3D-printable solids (STL / 3MF) directly from a scanned room or raw LiDAR surface mesh.
enum PrintModel {
    private static let realWall = 0.15
    private static let realFloor = 0.15
    private static let ceilingClass: UInt8 = 3

    static func safeFileName(_ base: String, format: PrintFormat) -> String {
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-_"))
        let cleaned = base.trimmingCharacters(in: .whitespacesAndNewlines)
            .unicodeScalars.map { allowed.contains($0) ? Character($0) : "-" }
        let name = String(cleaned).trimmingCharacters(in: CharacterSet(charactersIn: "-."))
        let clipped = String((name.isEmpty ? "vistara-scan" : name).prefix(64))
        return "\(clipped).\(format.fileExtension)"
    }

    nonisolated static func build(scan: Scan, surface: Mesh?, options: PrintOptions = PrintOptions()) -> PrintBuild {
        if !options.useSurface, !scan.rooms.isEmpty {
            return buildRooms(scan: scan, options: options)
        }
        if let surface, !surface.faces.isEmpty {
            return buildSurface(mesh: surface, options: options)
        }
        if !scan.rooms.isEmpty {
            return buildRooms(scan: scan, options: options)
        }
        return PrintBuild(parts: [], scale: options.scale > 0 ? options.scale : 1, widthMm: 0, depthMm: 0, heightMm: 0)
    }

    // MARK: Rooms

    private static func buildRooms(scan: Scan, options: PrintOptions) -> PrintBuild {
        let furniture = options.includeFurniture ? scan.furniture : []
        let bounds = rawBounds(rooms: scan.rooms, furniture: furniture)
        let scale = resolveScale(bounds: bounds, options: options, marginMm: options.minWallMillimetres * 2)
        let mmPerMetre = 1000.0 / scale
        let wallThick = max(realWall, max(0.4, options.minWallMillimetres) / mmPerMetre)
        let floorThick = max(realFloor, max(0.4, options.minFloorMillimetres) / mmPerMetre)

        var raw: [(String, Solid)] = []
        for (i, room) in scan.rooms.enumerated() {
            let solid = buildRoom(room, wallThick: wallThick, floorThick: floorThick, includeCeiling: options.includeCeiling)
            if !solid.isEmpty {
                raw.append((room.name.isEmpty ? "Room \(i + 1)" : room.name, solid))
            }
        }
        for piece in furniture {
            let solid = buildFurniture(piece)
            if !solid.isEmpty {
                raw.append((piece.category.isEmpty ? "Furniture" : piece.category, solid))
            }
        }
        return finalize(raw: raw, options: options, resolvedScale: scale)
    }

    private static func buildRoom(_ room: Scan.Room, wallThick: Double, floorThick: Double, includeCeiling: Bool) -> Solid {
        var solid = Solid()
        if room.floor.count >= 3 {
            addPrism(&solid, polygon: room.floor, low: room.level - floorThick, high: room.level)
            if includeCeiling {
                addPrism(&solid, polygon: room.floor, low: room.level + room.height, high: room.level + room.height + floorThick)
            }
        }

        struct Frame {
            let start: SIMD2<Double>
            let end: SIMD2<Double>
            let along: SIMD2<Double>
            let outward: SIMD2<Double>
        }
        var frames: [Frame] = []
        for wall in room.walls {
            let length = wall.length
            guard length > 1e-4 else { continue }
            let along = (wall.end - wall.start) / length
            let normal = SIMD2<Double>(-along.y, along.x)
            let mid = (wall.start + wall.end) * 0.5
            let probe = mid + normal * 0.05
            let outward = contains(room.floor, probe) ? -normal : normal
            frames.append(Frame(start: wall.start, end: wall.end, along: along, outward: outward))

            addWallBox(&solid, start: wall.start, along: along, outward: outward, left: 0, right: length,
                       low: room.level - floorThick, high: room.level, thick: wallThick)

            let holes = wall.openings.compactMap { opening -> (Double, Double, Double, Double)? in
                let left = max(0, opening.offset)
                let low = max(0, opening.sill)
                let right = min(length, opening.offset + opening.width)
                let high = min(room.height, opening.sill + opening.height)
                return right - left > 1e-4 && high - low > 1e-4 ? (left, low, right, high) : nil
            }
            for (left, bottom, right, top) in strips(around: holes, length: length, height: room.height) {
                addWallBox(&solid, start: wall.start, along: along, outward: outward, left: left, right: right,
                           low: room.level + bottom, high: room.level + top, thick: wallThick)
            }
        }

        for i in frames.indices {
            let first = frames[i]
            for j in frames.indices where i != j {
                let next = frames[j]
                guard simd_distance(first.end, next.start) <= 0.02 else { continue }
                guard simd_dot(first.along, next.outward) > 0.05 else { continue }
                let c = first.end
                let p1 = c + first.outward * wallThick
                let p2 = c + (first.outward + next.outward) * wallThick
                let p3 = c + next.outward * wallThick
                addPrism(&solid, polygon: [c, p1, p2, p3], low: room.level - floorThick, high: room.level + room.height)
            }
        }
        return solid
    }

    private static func addWallBox(_ solid: inout Solid, start: SIMD2<Double>, along: SIMD2<Double>, outward: SIMD2<Double>,
                                   left: Double, right: Double, low: Double, high: Double, thick: Double) {
        guard right - left > 1e-4, high - low > 1e-4, thick > 1e-4 else { return }
        let a = start + along * left
        let b = start + along * right
        let c = b + outward * thick
        let d = a + outward * thick
        addPrism(&solid, polygon: [a, b, c, d], low: low, high: high)
    }

    private static func addPrism(_ solid: inout Solid, polygon: [SIMD2<Double>], low: Double, high: Double) {
        guard polygon.count >= 3, high - low > 1e-5 else { return }
        var corners = polygon
        let area2 = signedArea2(corners)
        guard abs(area2) > 1e-8 else { return }
        if area2 > 0 { corners.reverse() }

        let tris = triangulate(corners)
        let yLow = Float(low)
        let yHigh = Float(high)
        for (a, b, c) in tris {
            let (pa, pb, pc) = (corners[a], corners[b], corners[c])
            solid.addTriangle(SIMD3(Float(pa.x), yHigh, Float(pa.y)), SIMD3(Float(pb.x), yHigh, Float(pb.y)), SIMD3(Float(pc.x), yHigh, Float(pc.y)))
            solid.addTriangle(SIMD3(Float(pa.x), yLow, Float(pa.y)), SIMD3(Float(pc.x), yLow, Float(pc.y)), SIMD3(Float(pb.x), yLow, Float(pb.y)))
        }
        for i in corners.indices {
            let a = corners[i]
            let b = corners[(i + 1) % corners.count]
            let aLow = SIMD3(Float(a.x), yLow, Float(a.y))
            let bLow = SIMD3(Float(b.x), yLow, Float(b.y))
            let bHigh = SIMD3(Float(b.x), yHigh, Float(b.y))
            let aHigh = SIMD3(Float(a.x), yHigh, Float(a.y))
            solid.addTriangle(aLow, bLow, bHigh)
            solid.addTriangle(aLow, bHigh, aHigh)
        }
    }

    private static func buildFurniture(_ piece: Scan.Furniture) -> Solid {
        var solid = Solid()
        let half = SIMD3<Float>(Float(piece.size.x / 2), Float(piece.size.y / 2), Float(piece.size.z / 2))
        guard half.x > 1e-5, half.y > 1e-5, half.z > 1e-5 else { return solid }
        let q = simd_normalize(simd_quatf(ix: Float(piece.rotation.x), iy: Float(piece.rotation.y), iz: Float(piece.rotation.z), r: Float(piece.rotation.w)))
        let origin = SIMD3<Float>(Float(piece.position.x), Float(piece.position.y), Float(piece.position.z))
        func at(_ sx: Float, _ sy: Float, _ sz: Float) -> SIMD3<Float> {
            q.act(SIMD3(sx * half.x, sy * half.y, sz * half.z)) + origin
        }
        let p000 = at(-1, -1, -1), p100 = at(1, -1, -1), p110 = at(1, 1, -1), p010 = at(-1, 1, -1)
        let p001 = at(-1, -1, 1), p101 = at(1, -1, 1), p111 = at(1, 1, 1), p011 = at(-1, 1, 1)
        solid.addQuad(p001, p101, p111, p011)
        solid.addQuad(p100, p000, p010, p110)
        solid.addQuad(p101, p100, p110, p111)
        solid.addQuad(p000, p001, p011, p010)
        solid.addQuad(p011, p111, p110, p010)
        solid.addQuad(p000, p100, p101, p001)
        return solid
    }

    // MARK: Raw LiDAR Surface

    private static func buildSurface(mesh: Mesh, options: PrintOptions) -> PrintBuild {
        struct VertexKey: Hashable { let x: Int32; let y: Int32; let z: Int32 }
        var welded: [SIMD3<Float>] = []
        var lookup: [VertexKey: Int] = [:]
        func weld(_ p: SIMD3<Float>) -> Int {
            let key = VertexKey(x: Int32((p.x * 10000).rounded()), y: Int32((p.y * 10000).rounded()), z: Int32((p.z * 10000).rounded()))
            if let existing = lookup[key] { return existing }
            let id = welded.count
            welded.append(p)
            lookup[key] = id
            return id
        }

        var tris: [(Int, Int, Int)] = []
        var low = SIMD3<Float>(repeating: .greatestFiniteMagnitude)
        var high = SIMD3<Float>(repeating: -.greatestFiniteMagnitude)
        for i in mesh.faces.indices {
            if !options.includeCeiling, i < mesh.classes.count, mesh.classes[i] == ceilingClass { continue }
            let f = mesh.faces[i]
            let (ia, ib, ic) = (Int(f.x), Int(f.y), Int(f.z))
            guard ia < mesh.vertices.count, ib < mesh.vertices.count, ic < mesh.vertices.count else { continue }
            let (a, b, c) = (mesh.vertices[ia], mesh.vertices[ib], mesh.vertices[ic])
            guard simd_length_squared(simd_cross(b - a, c - a)) > 1e-12 else { continue }
            let (wa, wb, wc) = (weld(a), weld(b), weld(c))
            guard wa != wb, wb != wc, wc != wa else { continue }
            tris.append((wa, wb, wc))
            low = simd_min(low, simd_min(a, simd_min(b, c)))
            high = simd_max(high, simd_max(a, simd_max(b, c)))
        }
        guard !tris.isEmpty else {
            return PrintBuild(parts: [], scale: options.scale > 0 ? options.scale : 1, widthMm: 0, depthMm: 0, heightMm: 0)
        }

        let scale = resolveScale(bounds: (low, high), options: options, marginMm: options.minWallMillimetres * 2)
        let mmPerMetre = 1000.0 / scale
        let thickness = Float(max(0.02, max(0.4, options.minWallMillimetres) / mmPerMetre))

        struct Edge: Hashable { let from: Int; let to: Int }
        var directed = Set<Edge>()
        var normals = [SIMD3<Float>](repeating: .zero, count: welded.count)
        for (a, b, c) in tris {
            directed.insert(Edge(from: a, to: b))
            directed.insert(Edge(from: b, to: c))
            directed.insert(Edge(from: c, to: a))
            let cross = simd_cross(welded[b] - welded[a], welded[c] - welded[a])
            normals[a] += cross
            normals[b] += cross
            normals[c] += cross
        }
        let openEdges = directed.filter { !directed.contains(Edge(from: $0.to, to: $0.from)) }

        var solid = Solid()
        if openEdges.isEmpty {
            for (a, b, c) in tris { solid.addTriangle(welded[a], welded[b], welded[c]) }
        } else {
            let back = welded.indices.map { i -> SIMD3<Float> in
                let len = simd_length(normals[i])
                let n = len > 1e-12 ? normals[i] / len : SIMD3<Float>(0, 1, 0)
                return welded[i] - n * thickness
            }
            for (a, b, c) in tris {
                solid.addTriangle(welded[a], welded[b], welded[c])
                solid.addTriangle(back[a], back[c], back[b])
            }
            for edge in openEdges {
                solid.addTriangle(welded[edge.from], back[edge.from], back[edge.to])
                solid.addTriangle(welded[edge.from], back[edge.to], welded[edge.to])
            }
        }
        return finalize(raw: [("Scan", solid)], options: options, resolvedScale: scale)
    }

    // MARK: Geometry helpers

    private static func contains(_ floor: [SIMD2<Double>], _ point: SIMD2<Double>) -> Bool {
        var inside = false
        var j = floor.count - 1
        for i in floor.indices {
            let (a, b) = (floor[j], floor[i])
            if (a.y > point.y) != (b.y > point.y), point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x {
                inside.toggle()
            }
            j = i
        }
        return inside
    }

    private static func signedArea2(_ corners: [SIMD2<Double>]) -> Double {
        var sum = 0.0
        for i in corners.indices {
            let a = corners[i]
            let b = corners[(i + 1) % corners.count]
            sum += a.x * b.y - b.x * a.y
        }
        return sum
    }

    private static func triangulate(_ corners: [SIMD2<Double>]) -> [(Int, Int, Int)] {
        var result: [(Int, Int, Int)] = []
        var left = Array(corners.indices)
        if signedArea2(corners) > 0 { left.reverse() }
        func cross(_ a: SIMD2<Double>, _ b: SIMD2<Double>, _ c: SIMD2<Double>) -> Double {
            (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)
        }
        while left.count > 3 {
            var ear = -1
            for i in left.indices {
                let a = left[(i + left.count - 1) % left.count]
                let b = left[i]
                let c = left[(i + 1) % left.count]
                guard cross(corners[a], corners[b], corners[c]) < -1e-9 else { continue }
                var clear = true
                for p in left where p != a && p != b && p != c {
                    if cross(corners[a], corners[b], corners[p]) <= 1e-9,
                       cross(corners[b], corners[c], corners[p]) <= 1e-9,
                       cross(corners[c], corners[a], corners[p]) <= 1e-9 {
                        clear = false
                        break
                    }
                }
                if clear { ear = i; break }
            }
            if ear < 0 { ear = 0 }
            result.append((left[(ear + left.count - 1) % left.count], left[ear], left[(ear + 1) % left.count]))
            left.remove(at: ear)
        }
        if left.count == 3 { result.append((left[0], left[1], left[2])) }
        return result
    }

    private static func strips(around holes: [(Double, Double, Double, Double)], length: Double, height: Double) -> [(Double, Double, Double, Double)] {
        let cuts = Array(Set(holes.flatMap { [$0.0, $0.2] } + [0, length])).sorted()
        var out: [(Double, Double, Double, Double)] = []
        for i in 0..<(cuts.count - 1) {
            let (left, right) = (cuts[i], cuts[i + 1])
            var from = 0.0
            for hole in holes.filter({ $0.0 < right - 1e-5 && $0.2 > left + 1e-5 }).sorted(by: { $0.1 < $1.1 }) {
                if hole.1 > from + 1e-5 { out.append((left, from, right, hole.1)) }
                from = max(from, hole.3)
            }
            if from < height - 1e-5 { out.append((left, from, right, height)) }
        }
        return out
    }

    private static func rawBounds(rooms: [Scan.Room], furniture: [Scan.Furniture]) -> (SIMD3<Float>, SIMD3<Float>) {
        var low = SIMD3<Float>(repeating: .greatestFiniteMagnitude)
        var high = SIMD3<Float>(repeating: -.greatestFiniteMagnitude)
        for room in rooms {
            for c in room.floor {
                low = simd_min(low, SIMD3(Float(c.x), Float(room.level), Float(c.y)))
                high = simd_max(high, SIMD3(Float(c.x), Float(room.level + room.height), Float(c.y)))
            }
        }
        for piece in furniture {
            let radius = Float(simd_length(piece.size) / 2)
            let p = SIMD3<Float>(Float(piece.position.x), Float(piece.position.y), Float(piece.position.z))
            low = simd_min(low, p - SIMD3(repeating: radius))
            high = simd_max(high, p + SIMD3(repeating: radius))
        }
        return (low, high)
    }

    private static func resolveScale(bounds: (SIMD3<Float>, SIMD3<Float>), options: PrintOptions, marginMm: Double) -> Double {
        if options.scale > 0 { return options.scale }
        let span = bounds.1 - bounds.0
        let longest = Double(max(span.x, max(span.y, span.z)))
        guard longest > 1e-6 else { return 1 }
        let target = max(10.0, options.fitMillimetres - marginMm)
        return max(1.0, ceil(longest * 1000.0 / target))
    }

    private static func finalize(raw: [(String, Solid)], options: PrintOptions, resolvedScale: Double) -> PrintBuild {
        guard !raw.isEmpty, raw.contains(where: { !$0.1.isEmpty }) else {
            return PrintBuild(parts: [], scale: options.scale > 0 ? options.scale : 1, widthMm: 0, depthMm: 0, heightMm: 0)
        }
        let mmPerMetre = Float(1000.0 / resolvedScale)
        func toSlicer(_ p: SIMD3<Float>) -> SIMD3<Float> {
            SIMD3(p.x * mmPerMetre, -p.z * mmPerMetre, p.y * mmPerMetre)
        }
        var minSlicer = SIMD3<Float>(repeating: .greatestFiniteMagnitude)
        var maxSlicer = SIMD3<Float>(repeating: -.greatestFiniteMagnitude)
        for (_, solid) in raw {
            for v in solid.vertices {
                let s = toSlicer(v)
                minSlicer = simd_min(minSlicer, s)
                maxSlicer = simd_max(maxSlicer, s)
            }
        }
        let shift = SIMD3((minSlicer.x + maxSlicer.x) / 2, (minSlicer.y + maxSlicer.y) / 2, minSlicer.z)
        let parts = raw.compactMap { name, solid -> PrintPart? in
            guard !solid.isEmpty else { return nil }
            let mapped = solid.vertices.map { toSlicer($0) - shift }
            return PrintPart(name: name, vertices: mapped, triangles: solid.triangles)
        }
        let size = maxSlicer - minSlicer
        return PrintBuild(parts: parts, scale: resolvedScale, widthMm: Double(size.x), depthMm: Double(size.y), heightMm: Double(size.z))
    }

    private struct Solid {
        struct Key: Hashable { let x: Int32; let y: Int32; let z: Int32 }
        var vertices: [SIMD3<Float>] = []
        var triangles: [SIMD3<UInt32>] = []
        private var lookup: [Key: UInt32] = [:]

        var isEmpty: Bool { triangles.isEmpty }

        private mutating func vertex(_ p: SIMD3<Float>) -> UInt32 {
            let key = Key(x: Int32((p.x * 100000).rounded()), y: Int32((p.y * 100000).rounded()), z: Int32((p.z * 100000).rounded()))
            if let existing = lookup[key] { return existing }
            let id = UInt32(vertices.count)
            vertices.append(p)
            lookup[key] = id
            return id
        }

        mutating func addTriangle(_ a: SIMD3<Float>, _ b: SIMD3<Float>, _ c: SIMD3<Float>) {
            guard simd_length_squared(simd_cross(b - a, c - a)) > 1e-14 else { return }
            let (ia, ib, ic) = (vertex(a), vertex(b), vertex(c))
            guard ia != ib, ib != ic, ic != ia else { return }
            triangles.append(SIMD3(ia, ib, ic))
        }

        mutating func addQuad(_ a: SIMD3<Float>, _ b: SIMD3<Float>, _ c: SIMD3<Float>, _ d: SIMD3<Float>) {
            addTriangle(a, b, c)
            addTriangle(a, c, d)
        }
    }
}

/// Minimal PKWARE ZIP writer (Store method with IEEE CRC-32) for 3MF archives without third-party dependencies.
private enum SimpleZip {
    private static let crcTable: [UInt32] = (0..<256).map { i in
        var c = UInt32(i)
        for _ in 0..<8 { c = (c & 1) != 0 ? (0xEDB88320 ^ (c >> 1)) : (c >> 1) }
        return c
    }

    private static func crc32(_ data: Data) -> UInt32 {
        var crc: UInt32 = 0xFFFFFFFF
        for byte in data { crc = crcTable[Int((crc ^ UInt32(byte)) & 0xFF)] ^ (crc >> 8) }
        return crc ^ 0xFFFFFFFF
    }

    static func pack(_ entries: [(String, Data)]) -> Data {
        var archive = Data()
        var central = Data()
        func put16(_ into: inout Data, _ v: UInt16) { var le = v.littleEndian; withUnsafeBytes(of: &le) { into.append(contentsOf: $0) } }
        func put32(_ into: inout Data, _ v: UInt32) { var le = v.littleEndian; withUnsafeBytes(of: &le) { into.append(contentsOf: $0) } }

        for (name, body) in entries {
            let nameData = Data(name.utf8)
            let crc = crc32(body)
            let size = UInt32(body.count)
            let offset = UInt32(archive.count)

            // Local file header
            put32(&archive, 0x04034B50)
            put16(&archive, 20)
            put16(&archive, 0x0800)
            put16(&archive, 0)
            put16(&archive, 0)
            put16(&archive, 0)
            put32(&archive, crc)
            put32(&archive, size)
            put32(&archive, size)
            put16(&archive, UInt16(nameData.count))
            put16(&archive, 0)
            archive.append(nameData)
            archive.append(body)

            // Central directory header
            put32(&central, 0x02014B50)
            put16(&central, 20)
            put16(&central, 20)
            put16(&central, 0x0800)
            put16(&central, 0)
            put16(&central, 0)
            put16(&central, 0)
            put32(&central, crc)
            put32(&central, size)
            put32(&central, size)
            put16(&central, UInt16(nameData.count))
            put16(&central, 0)
            put16(&central, 0)
            put16(&central, 0)
            put16(&central, 0)
            put32(&central, 0)
            put32(&central, offset)
            central.append(nameData)
        }

        let centralOffset = UInt32(archive.count)
        archive.append(central)
        // End of central directory
        put32(&archive, 0x06054B50)
        put16(&archive, 0)
        put16(&archive, 0)
        put16(&archive, UInt16(entries.count))
        put16(&archive, UInt16(entries.count))
        put32(&archive, UInt32(central.count))
        put32(&archive, centralOffset)
        put16(&archive, 0)
        return archive
    }
}
