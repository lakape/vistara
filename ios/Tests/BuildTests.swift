import ImageIO
import simd
import UniformTypeIdentifiers
import XCTest
@testable import Vistara

/// Builds an invented room from a scan on disk, coarser than for a user.
final class BuildTests: XCTestCase {
    static let coarse = Rebuild.Detail(cell: 0.05, texel: 0.012, side: 1024, pictures: 2, triangles: 50_000)

    private let room = InventedRoom()
    private var root: URL!
    private var folder: ScanFolder!

    override func setUpWithError() throws {
        root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        folder = try Self.scan(in: root)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    // MARK: Tests

    func testRoomLiesWhereItIsAndHasItsColours() throws {
        let before = try files()
        XCTAssertTrue(try folder.build(Self.coarse, Work(cores: { 4 }), report: report))
        let built = try XCTUnwrap(folder.readBuilt())
        XCTAssertEqual(try files(), before)

        let far = built.surface.vertices.map { abs(room.distance($0)) }.sorted()
        XCTAssertLessThan(far[far.count / 2], 0.006)
        XCTAssertLessThan(far[far.count * 9 / 10], 0.025)

        // Where the middle of each triangle is, what the picture shows there and what the room has there, each as large as the triangle.
        let pictures = try built.pictures.map { try XCTUnwrap(Picture.pixels($0, size: nil)) }
        var (looks, all, turned) = ([(ratio: Float, isRight: Bool, area: Float)](), Float(0), Float(0))
        var floor: [[SIMD2<Float>]] = []
        // Behind the cupboard nobody sees which way the surface looks.
        let cupboard = InventedRoom.Box(low: [2.49, -0.1, -0.1], high: [3.3, 1.31, 0.91], color: .zero)
        for (part, picture) in zip(built.surface.parts, pictures) {
            for t in stride(from: 0, to: part.count, by: 3) {
                let ids = (0..<3).map { Int(part[t + $0]) }
                let (a, b, c) = (built.surface.vertices[ids[0]], built.surface.vertices[ids[1]], built.surface.vertices[ids[2]])
                let normal = simd_cross(b - a, c - a)
                let (middle, area) = ((a + b + c) / 3, simd_length(normal) / 2)
                all += area
                if cupboard.distance(middle) > 0, simd_dot(normal, SIMD3(1.4, 1.4, 1.6) - middle) < 0 { turned += area }
                if max(abs(a.y), abs(b.y), abs(c.y)) < 0.05 { floor.append([a, b, c].map { [$0.x, $0.z] }) }
                let spot = (built.surface.spots[ids[0]] + built.surface.spots[ids[1]] + built.surface.spots[ids[2]]) / 3 * SIMD2(Float(picture.width), Float(picture.height))
                let shown = light(picture.values[Int(spot.y) * picture.width + Int(spot.x)])
                let real = room.light(middle)
                let ratio = shown.sum() / real.sum()
                looks.append((ratio, simd_length(simd_normalize(shown) - simd_normalize(real)) < 0.12, area))
            }
        }
        // The inner sides of the room and the cupboard.
        XCTAssertEqual(all, 46.7, accuracy: 3)
        XCTAssertLessThan(turned, 0.002, "the front looks into the room, without slits and splinters")
        XCTAssertEqual(holes(in: floor), [], "no holes where only the iPhone's own surface knows the floor")
        XCTAssertGreaterThan(looks.filter(\.isRight).reduce(0) { $0 + $1.area } / all, 0.85)
        // The photos were up to 4 times as bright as others. The room is not.
        looks.sort { $0.ratio < $1.ratio }
        let usual = looks[looks.count / 2].ratio
        XCTAssertGreaterThan(looks.filter { abs($0.ratio / usual - 1) < 0.35 }.reduce(0) { $0 + $1.area } / all, 0.8)
    }

    func testStoppingLeavesTheScanAsItWas() throws {
        let (before, coarser) = (try files(), Rebuild.Detail(cell: 0.1, texel: 0.03, side: 512, pictures: 2, triangles: 50_000))
        for share in [0.02, 0.5, 0.9, 1] {
            var stops = false
            let work = Work(cores: {
                if stops { throw Work.Stop.cancelled }
                return 4
            }, report: { if $0 >= share { stops = true } })
            // Only the last moment is left for a share of 1: everything is built, but not kept yet.
            XCTAssertThrowsError(try folder.build(coarser, work, report: { painted, photos in
                stops = true
                return self.report(painted, photos)
            })) { XCTAssertEqual($0 as? Work.Stop, .cancelled) }
            XCTAssertEqual(try files(), before)
            XCTAssertFalse(FileManager.default.fileExists(atPath: folder.cache.path))
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: URL.temporaryDirectory.path).filter { $0.hasSuffix(".rebuild") }, [])
    }

    @MainActor func testResultStaysOnTheIPhone() async throws {
        let builder = Builder()
        await builder.start(folder, Self.coarse)?.value
        XCTAssertEqual(builder.state(of: folder), .idle)
        let built = try XCTUnwrap(folder.readBuilt())
        XCTAssertGreaterThan(built.report.megabytes, 0)
        XCTAssertGreaterThan(built.report.seconds, 0)
        XCTAssertEqual(built.report.photos, 24)

        let zip = try Data(contentsOf: folder.zip())
        XCTAssertNotNil(zip.range(of: Data("mesh.ply".utf8)))
        for name in ["cache", "surface.bin", "report.json"] { XCTAssertNil(zip.range(of: Data(name.utf8)), name) }
        XCTAssertFalse(try Outgoing(folder).offer.files.contains { $0.name.contains("cache") })
        XCTAssertNotNil(folder.readBuilt(), "sharing keeps it")

        // A broken file only means that the room is built again.
        try Data([1, 2, 3]).write(to: folder.cache.appending(path: "surface.bin"))
        XCTAssertNil(folder.readBuilt())
        XCTAssertNoThrow(try folder.read())
    }

    // MARK: Helpers

    /// The places of the floor, away from the walls and the cupboard, that no triangle covers.
    private func holes(in floor: [[SIMD2<Float>]]) -> [SIMD2<Float>] {
        func side(_ a: SIMD2<Float>, _ b: SIMD2<Float>, _ p: SIMD2<Float>) -> Float { (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x) }
        var holes: [SIMD2<Float>] = []
        for x in stride(from: Float(0.153), to: 3.1, by: 0.05) {
            for z in stride(from: Float(0.153), to: 2.7, by: 0.05) where x < 2.35 || z > 1.05 {
                let p = SIMD2(x, z)
                if !floor.contains(where: { side($0[0], $0[1], p) <= 0 && side($0[1], $0[2], p) <= 0 && side($0[2], $0[0], p) <= 0 }) { holes.append(p) }
            }
        }
        return holes
    }

    private func report(_ made: Painted, _ photos: Int) -> BuildReport {
        BuildReport(seconds: 1, megabytes: 1, heat: .nominal, photos: photos, triangles: made.parts.reduce(0) { $0 + $1.count / 3 })
    }

    private func light(_ pixel: SIMD4<UInt8>) -> SIMD3<Float> {
        let c = SIMD3(Float(pixel.x), Float(pixel.y), Float(pixel.z)) / 255
        return SIMD3(powf(c.x, 2.2), powf(c.y, 2.2), powf(c.z, 2.2))
    }

    /// Everything the scan consists of.
    private func files() throws -> [String: Data] {
        var result: [String: Data] = [:]
        for case let name as String in try XCTUnwrap(FileManager.default.enumerator(atPath: folder.url.path)) where !name.hasPrefix("cache") {
            result[name] = (try? Data(contentsOf: folder.url.appending(path: name))) ?? Data()
        }
        return result
    }

    /// The photos and depth pictures of the invented room. They are drawn once, because that takes a while.
    private static let shots: [(frame: Scan.Frame, photo: Data, depth: Data)] = {
        let (room, frames) = (InventedRoom(), InventedRoom().frames(8, width: 320, height: 240))
        var shots = [(frame: Scan.Frame, photo: Data, depth: Data)?](repeating: nil, count: frames.count)
        shots.withUnsafeMutableBufferPointer { shots in
            let shots = shots
            DispatchQueue.concurrentPerform(iterations: frames.count) { i in
                let photo = room.photo(frames[i], 320, 240)
                shots[i] = (frames[i], jpeg(photo, 320, 240), Picture.png(room.depth(frames[i], 96, 72), width: 96, height: 72)!)
            }
        }
        return shots.map { $0! }
    }()

    private static func jpeg(_ photo: [SIMD4<UInt8>], _ width: Int, _ height: Int) -> Data {
        let provider = CGDataProvider(data: photo.withUnsafeBytes { Data($0) } as CFData)!
        let image = CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipLast.rawValue), provider: provider, decode: nil, shouldInterpolate: false,
                            intent: .defaultIntent)!
        let data = NSMutableData()
        let target = CGImageDestinationCreateWithData(data, UTType.jpeg.identifier as CFString, 1, nil)!
        CGImageDestinationAddImage(target, image, [kCGImageDestinationLossyCompressionQuality: 0.95] as CFDictionary)
        CGImageDestinationFinalize(target)
        return data as Data
    }

    /// The invented room as an iPhone with LiDAR would have scanned it. Its surface knows nothing of the cupboard.
    static func scan(in root: URL) throws -> ScanFolder {
        let folder = try ScanFolder.create(in: root, at: Date(timeIntervalSince1970: 1_800_000_000))
        let size = SIMD3<Double>(InventedRoom.size)
        let corners: [SIMD2<Double>] = [[0, 0], [size.x, 0], [size.x, size.z], [0, size.z]]
        let room = Scan.Room(id: "room", name: "Bedroom", floor: corners, level: 0, height: size.y,
                             walls: corners.indices.map { Scan.Wall(start: corners[$0], end: corners[($0 + 1) % 4]) })
        let cupboard = Scan.Furniture(id: "cupboard", category: "storage", position: [2.85, 0.65, 0.45], rotation: [0, 0, 0, 1], size: [0.7, 1.3, 0.9], confidence: 1)
        try folder.save(draft: Scan(id: folder.id, rooms: [room], furniture: [cupboard]))
        var mesh = Mesh()
        (mesh.vertices, mesh.faces) = InventedRoom.walls
        mesh.classes = [UInt8](repeating: 1, count: mesh.faces.count)
        try folder.save(mesh)
        for shot in shots { try folder.add(shot.frame, photo: shot.photo, depth: shot.depth) }
        try folder.finish()
        return folder
    }
}
