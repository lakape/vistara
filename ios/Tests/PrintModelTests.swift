import simd
import XCTest
@testable import Vistara

final class PrintModelTests: XCTestCase {
    private func sampleScan() throws -> Scan {
        try Scan.read(Data(contentsOf: HomeView.sample.url.appending(path: "scan.json")))
    }

    private func signedVolume(_ part: PrintPart) -> Double {
        var total = 0.0
        for tri in part.triangles {
            let a = part.vertices[Int(tri.x)]
            let b = part.vertices[Int(tri.y)]
            let c = part.vertices[Int(tri.z)]
            total += Double(simd_dot(a, simd_cross(b, c))) / 6.0
        }
        return total
    }

    func testSampleScanExportsValidStlAndThreeMf() throws {
        let scan = try sampleScan()
        let build = PrintModel.build(scan: scan, surface: nil, options: PrintOptions(scale: 50, includeFurniture: true))

        XCTAssertFalse(build.isEmpty)
        XCTAssertEqual(build.scale, 50)
        XCTAssertGreaterThan(build.parts.count, 1)
        for part in build.parts {
            XCTAssertGreaterThan(signedVolume(part), 0, "Part \(part.name) should have positive outward volume")
        }

        // Resting flat on Z = 0.
        let minZ = build.parts.flatMap(\.vertices).map(\.z).min() ?? 999
        XCTAssertEqual(minZ, 0, accuracy: 0.02)

        // Binary STL size check: 80-byte header + 4-byte count + 50 bytes per triangle.
        let stl = build.data(.stl)
        XCTAssertEqual(stl.count, 84 + build.triangleCount * 50)

        // 3MF ZIP starts with PK\x03\x04 and contains millimeter model XML.
        let threeMf = build.data(.threeMf)
        XCTAssertGreaterThan(threeMf.count, 200)
        XCTAssertEqual(threeMf[0], 0x50)
        XCTAssertEqual(threeMf[1], 0x4B)
        XCTAssertNotNil(String(data: threeMf, encoding: .isoLatin1)?.range(of: "unit=\"millimeter\""))
    }

    func testRawSurfaceThickensAndDropsCeiling() {
        var mesh = Mesh()
        mesh.vertices = [
            [0, 0, 0], [2, 0, 0], [2, 0, 2], [0, 0, 2],
            [0, 2.5, 0], [2, 2.5, 0], [2, 2.5, 2], [0, 2.5, 2],
        ]
        mesh.faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7]]
        mesh.classes = [2, 2, 3, 3]

        let scan = Scan(id: "surface-only", hasMesh: true)
        let build = PrintModel.build(scan: scan, surface: mesh, options: PrintOptions(scale: 50, includeCeiling: false, useSurface: true))
        XCTAssertEqual(build.parts.count, 1)
        XCTAssertGreaterThan(signedVolume(build.parts[0]), 0)
        XCTAssertLessThan(build.heightMm, 5.0)
        XCTAssertGreaterThan(build.heightMm, 1.5)
    }

    func testSafeFileName() {
        XCTAssertEqual(PrintModel.safeFileName("Living room", format: .threeMf), "Living-room.3mf")
        XCTAssertEqual(PrintModel.safeFileName("a/b", format: .stl), "a-b.stl")
    }
}
