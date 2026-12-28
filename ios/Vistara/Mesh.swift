import ARKit
import simd

/// The scanned surface. `ply` holds the bytes of mesh.ply, see docs/architecture.md.
struct Mesh: Equatable {
    var vertices: [SIMD3<Float>] = []
    var faces: [SIMD3<UInt32>] = []
    /// One per face: 0 none, 1 wall, 2 floor, 3 ceiling, 4 table, 5 seat, 6 window, 7 door.
    var classes: [UInt8] = []

    private static let vertexBytes = 12
    private static let faceBytes = 14

    private static func header(vertices: Int, faces: Int) -> String {
        """
        ply
        format binary_little_endian 1.0
        element vertex \(vertices)
        property float x
        property float y
        property float z
        element face \(faces)
        property list uchar int vertex_indices
        property uchar class
        end_header

        """
    }

    var ply: Data {
        var data = Data(Mesh.header(vertices: vertices.count, faces: faces.count).utf8)
        data.reserveCapacity(data.count + vertices.count * Mesh.vertexBytes + faces.count * Mesh.faceBytes)
        func append<T>(_ value: T) { withUnsafeBytes(of: value) { data.append(contentsOf: $0) } }
        for v in vertices {
            append((v.x.bitPattern.littleEndian, v.y.bitPattern.littleEndian, v.z.bitPattern.littleEndian))
        }
        for (face, kind) in zip(faces, classes) {
            data.append(3)
            append((face.x.littleEndian, face.y.littleEndian, face.z.littleEndian))
            data.append(kind)
        }
        return data
    }

    init() {}

    /// Reads what `ply` writes. Nil for anything else.
    init?(ply data: Data) {
        guard let end = data.range(of: Data("end_header\n".utf8)),
              let head = String(data: data[..<end.upperBound], encoding: .ascii) else { return nil }
        func count(_ element: String) -> Int? {
            head.split(separator: "\n").first { $0.hasPrefix("element \(element) ") }?.split(separator: " ").last.flatMap { Int($0) }
        }
        guard let vertexCount = count("vertex"), let faceCount = count("face"),
              vertexCount >= 0, faceCount >= 0, vertexCount <= data.count, faceCount <= data.count,
              head == Mesh.header(vertices: vertexCount, faces: faceCount),
              data.count - head.utf8.count == vertexCount * Mesh.vertexBytes + faceCount * Mesh.faceBytes else { return nil }
        vertices.reserveCapacity(vertexCount)
        faces.reserveCapacity(faceCount)
        classes.reserveCapacity(faceCount)
        data.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
            var at = head.utf8.count
            func word() -> UInt32 {
                defer { at += 4 }
                return UInt32(littleEndian: bytes.loadUnaligned(fromByteOffset: at, as: UInt32.self))
            }
            for _ in 0..<vertexCount {
                vertices.append(SIMD3(Float(bitPattern: word()), Float(bitPattern: word()), Float(bitPattern: word())))
            }
            for _ in 0..<faceCount {
                at += 1
                faces.append(SIMD3(word(), word(), word()))
                classes.append(bytes[at])
                at += 1
            }
        }
        guard faces.allSatisfy({ $0.max() < vertexCount }) else { return nil }
    }

    init(_ anchors: [ARMeshAnchor]) {
        for anchor in anchors {
            let geometry = anchor.geometry
            let first = UInt32(vertices.count)
            let source = geometry.vertices
            for i in 0..<source.count {
                let p = source.buffer.contents().advanced(by: source.offset + i * source.stride)
                    .assumingMemoryBound(to: (Float, Float, Float).self).pointee
                let world = anchor.transform * SIMD4(p.0, p.1, p.2, 1)
                vertices.append(SIMD3(world.x, world.y, world.z))
            }
            let indices = geometry.faces.buffer.contents().assumingMemoryBound(to: UInt32.self)
            for i in 0..<geometry.faces.count {
                faces.append(SIMD3(indices[i * 3], indices[i * 3 + 1], indices[i * 3 + 2]) &+ first)
                let kind = geometry.classification.map {
                    $0.buffer.contents().load(fromByteOffset: $0.offset + i * $0.stride, as: UInt8.self)
                } ?? 0
                classes.append(kind <= 7 ? kind : 0)
            }
        }
    }
}
