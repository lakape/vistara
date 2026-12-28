import ImageIO
import simd
import UniformTypeIdentifiers
import XCTest
@testable import Vistara

final class ScanTests: XCTestCase {
    private let sample = HomeView.sample.url.appending(path: "scan.json")
    private var root: URL!

    override func setUpWithError() throws {
        root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    // MARK: Format

    func testSampleKeepsItsContent() throws {
        let before = try Data(contentsOf: sample)
        let scan = try Scan.read(before)
        XCTAssertEqual(scan.valid(), scan)
        let after = try scan.data()
        XCTAssertEqual(try JSONSerialization.jsonObject(with: after) as? NSDictionary,
                       try JSONSerialization.jsonObject(with: before) as? NSDictionary)
    }

    func testNewerFormatIsRefused() {
        XCTAssertThrowsError(try Scan.read(Data(#"{"format": 2, "future": true}"#.utf8))) {
            guard case Scan.ReadError.newerFormat = $0 else { return XCTFail("\($0)") }
        }
    }

    func testOneBadPartDoesNotCostTheScan() throws {
        var scan = try Scan.read(Data(contentsOf: sample))
        let good = scan
        scan.furniture.append(scan.furniture[0])
        scan.furniture[1].id = "broken"
        scan.furniture[1].position.x = .nan
        scan.frames.append(scan.frames[0])
        XCTAssertEqual(scan.valid(), good)
        XCTAssertNoThrow(try scan.valid().data())
    }

    // MARK: Rooms

    /// A room of 5 by 4 metres, turned by 30 degrees and moved, with walls that run in both directions.
    private func room(floor: Bool = true, door: (Surface) -> Surface = { $0 }) throws -> Scan.Room {
        let turn = simd_float4x4(simd_quatf(angle: .pi / 6, axis: [0, 1, 0]))
        func place(_ x: Float, _ y: Float, _ z: Float, angle: Float) -> simd_float4x4 {
            var move = matrix_identity_float4x4
            move.columns.3 = [x, y, z, 1]
            return turn * move * simd_float4x4(simd_quatf(angle: angle, axis: [0, 1, 0]))
        }
        let walls = [
            Surface(transform: place(0, 0.25, -2, angle: 0), size: [5, 2.5, 0]),
            Surface(transform: place(2.5, 0.25, 0, angle: .pi / 2), size: [4, 2.5, 0]),
            Surface(transform: place(0, 0.25, 2, angle: 0), size: [5, 2.5, 0]),
            Surface(transform: place(-2.5, 0.25, 0, angle: .pi / 2), size: [4, 2.5, 0]),
        ]
        // 0.3 m from one end of the wall, and measured 2 cm below the floor.
        let opening = door(Surface(parent: walls[1].id, kind: .door, transform: place(2.5, 0.005, 1.25, angle: .pi / 2), size: [0.9, 2.05, 0]))
        let lying = place(0, -1, 0, angle: 0) * simd_float4x4(simd_quatf(angle: -.pi / 2, axis: [1, 0, 0]))
        let ground = Surface(transform: lying, size: [5, 4, 0], corners: [[-2.5, -2, 0], [2.5, -2, 0], [2.5, 2, 0], [-2.5, 2, 0]])
        return try XCTUnwrap(Scan.Room(id: UUID(), name: "Room", floor: floor ? ground : nil, walls: walls, openings: [opening]))
    }

    func testDoorSitsInItsWall() throws {
        let room = try room()
        XCTAssertTrue(room.isValid)
        XCTAssertEqual(room.level, -1, accuracy: 1e-4)
        XCTAssertEqual(room.height, 2.5, accuracy: 1e-4)
        XCTAssertEqual(room.walls.map(\.openings.count), [0, 1, 0, 0])
        let door = room.walls[1].openings[0]
        XCTAssertEqual(door.kind, .door)
        XCTAssertEqual(door.offset, 2.8, accuracy: 1e-3)
        XCTAssertEqual(door.sill, 0)
        XCTAssertEqual(door.width, 0.9, accuracy: 1e-4)
        XCTAssertEqual(door.height, 2.05, accuracy: 1e-4)
    }

    func testWallsRunAroundTheRoomLikeInTheSample() throws {
        for room in [try room(), try room(floor: false), try Scan.read(Data(contentsOf: sample)).rooms[0]] {
            XCTAssertEqual(room.floor.count, 4)
            for i in 0..<4 {
                let (wall, next) = (room.walls[i], room.walls[(i + 1) % 4])
                XCTAssertLessThan(simd_distance(wall.end, next.start), 1e-3)
                XCTAssertTrue(room.floor.contains { simd_distance($0, wall.start) < 1e-3 })
            }
        }
    }

    func testDoorWithoutParentAndTooHighStillFits() throws {
        let room = try room {
            var door = $0
            door.parent = nil
            door.size.y = 4
            return door
        }
        XCTAssertEqual(room.walls[1].openings.count, 1)
        XCTAssertLessThanOrEqual(room.walls[1].openings[0].sill + room.walls[1].openings[0].height, room.height + 0.05)
    }

    // MARK: Files

    func testMeshBytes() throws {
        var mesh = Mesh()
        mesh.vertices = [[0, 0, 0], [1, 0, 0], [0, 1, -2.5]]
        mesh.faces = [[0, 1, 2]]
        mesh.classes = [7]
        let data = mesh.ply
        let body = try XCTUnwrap(data.range(of: Data("end_header\n".utf8))).upperBound
        XCTAssertEqual(data.count - body, 3 * 12 + 14)
        XCTAssertEqual([UInt8](data[(body + 32)...]), [0, 0, 0x20, 0xC0, 3, 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 7])
        XCTAssertEqual(Mesh(ply: data), mesh)
        XCTAssertNil(Mesh(ply: data.dropLast()))
    }

    func testDepthIsMillimetresIn16Bit() throws {
        let depth = try buffer(kCVPixelFormatType_DepthFloat32, [[Float32(0.001), 1.2344], [.nan, 80]])
        let trust = try buffer(kCVPixelFormatType_OneComponent8, [[UInt8(2), 1], [2, 2]])
        let png = try XCTUnwrap(Picture.depth(depth, confidence: trust))
        // Colour type grey with 16 bits, straight from the header.
        XCTAssertEqual([UInt8](png[16..<26]), [0, 0, 0, 2, 0, 0, 0, 2, 16, 0])
        XCTAssertEqual(try grey(png), [1, 1234, 0, 65535])
        XCTAssertNil(png.range(of: Data("eXIf".utf8)))

        let doubted = try buffer(kCVPixelFormatType_OneComponent8, [[UInt8(0), 1], [1, 1]])
        XCTAssertEqual(try grey(XCTUnwrap(Picture.depth(depth, confidence: doubted)))[0], 0)
    }

    func testPhotoHasNoMetadata() throws {
        let photo = try XCTUnwrap(Picture.jpeg(buffer(kCVPixelFormatType_32BGRA, [[UInt32(0xFF00_80FF), 0], [0, 0]])))
        XCTAssertNotNil(CGImageSourceCreateWithData(photo as CFData, nil).flatMap { CGImageSourceCreateImageAtIndex($0, 0, nil) })
        for word in ["Exif", "ICC_PROFILE", "http://ns.adobe.com"] { XCTAssertNil(photo.range(of: Data(word.utf8)), word) }

        // The same photo with a place in it.
        let tagged = NSMutableData()
        let target = try XCTUnwrap(CGImageDestinationCreateWithData(tagged, UTType.jpeg.identifier as CFString, 1, nil))
        let source = try XCTUnwrap(CGImageSourceCreateWithData(photo as CFData, nil))
        CGImageDestinationAddImageFromSource(target, source, 0, [kCGImagePropertyGPSDictionary: [kCGImagePropertyGPSLatitude: 1.5]] as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(target))
        XCTAssertNotNil((tagged as Data).range(of: Data("Exif".utf8)))
        XCTAssertNil(try XCTUnwrap(Picture.withoutMetadata(tagged as Data)).range(of: Data("Exif".utf8)))
    }

    // MARK: Recording

    func testInterruptedScanStaysReadable() throws {
        let scan = try Scan.read(Data(contentsOf: sample))
        let folder = try ScanFolder.create(in: root)
        var mesh = Mesh()
        mesh.vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]]
        mesh.faces = [[0, 1, 2]]
        mesh.classes = [1]
        var draft = scan
        (draft.frames, draft.hasMesh) = ([], false)
        try folder.save(draft: draft)
        try folder.save(mesh)
        try folder.add(scan.frames[0], photo: Data([1]), depth: Data([2]))
        // The app died in the middle of the next line.
        let log = try FileHandle(forWritingTo: folder.url.appending(path: "frames.jsonl"))
        try log.seekToEnd()
        try log.write(contentsOf: Data(#"{"photo": "photos/0002"#.utf8))
        try log.close()
        XCTAssertThrowsError(try folder.read())

        ScanFolder.recover(in: root)
        let saved = try folder.read()
        XCTAssertEqual(saved.id, folder.id)
        XCTAssertEqual(saved.rooms, scan.rooms)
        XCTAssertEqual(saved.frames, scan.frames)
        XCTAssertTrue(saved.hasMesh)
        XCTAssertEqual(folder.readMesh(), mesh)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.url.path).sorted(), ["depth", "mesh.ply", "photos", "scan.json"])
        XCTAssertEqual(try Data(contentsOf: folder.zip()).prefix(2), Data("PK".utf8))
    }

    func testEmptyRecordingLeavesNothing() throws {
        let folder = try ScanFolder.create(in: root)
        XCTAssertNil(try folder.finish())
        XCTAssertEqual(ScanFolder.all(in: root), [])
    }

    func testRecoveryLeavesForeignFilesAlone() throws {
        let foreign = root.appending(path: "copy.zip")
        try Data([1]).write(to: foreign)
        ScanFolder.recover(in: root)
        XCTAssertEqual(try Data(contentsOf: foreign), Data([1]))
    }

    // MARK: Photos and lengths

    func testPhotosAreSpacedAndSharp() {
        var picker = PhotoPicker()
        var time = 0.0
        var x: Float = 0
        func step(_ metres: Float) -> Bool {
            time += 0.1
            x += metres
            var pose = matrix_identity_float4x4
            pose.columns.3.x = x
            let wants = picker.wants(pose, time: time, exposure: 0.01, focal: 1450)
            if wants { picker.took(pose) }
            return wants
        }
        XCTAssertFalse(step(0))
        XCTAssertTrue(step(0))
        XCTAssertEqual((0..<40).filter { _ in step(0.02) }.count, 2)
        XCTAssertFalse(step(1), "too fast")
        XCTAssertTrue(step(0))
    }

    func testLengthsLookLikeInTheCore() {
        let lengths: [(Double, String, String)] = [
            (0.85, "85 cm", "2 ft 9 1/2 in"), (0.005, "0,5 cm", "1/4 in"), (0.9999, "1 m", "3 ft 3 3/8 in"),
            (1.254, "1,254 m", "4 ft 1 3/8 in"), (0.3048, "30,5 cm", "1 ft"), (2.4384, "2,438 m", "8 ft"),
            (3218.688, "3,22 km", "2 mi"), (0, "0 cm", "0 in"), (-0.5, "-50 cm", "-1 ft 7 5/8 in"),
        ]
        for (metres, metric, imperial) in lengths {
            XCTAssertEqual(Length.show(metres, .metric, Locale(identifier: "de")), metric)
            XCTAssertEqual(Length.show(metres, .imperial, Locale(identifier: "en")), imperial)
        }
    }

    // MARK: Helpers

    private func buffer<T>(_ format: OSType, _ rows: [[T]]) throws -> CVPixelBuffer {
        var made: CVPixelBuffer?
        CVPixelBufferCreate(nil, rows[0].count, rows.count, format, [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &made)
        let buffer = try XCTUnwrap(made)
        CVPixelBufferLockBaseAddress(buffer, [])
        defer { CVPixelBufferUnlockBaseAddress(buffer, []) }
        for (y, row) in rows.enumerated() {
            row.withUnsafeBytes {
                CVPixelBufferGetBaseAddress(buffer)!.advanced(by: y * CVPixelBufferGetBytesPerRow(buffer)).copyMemory(from: $0.baseAddress!, byteCount: $0.count)
            }
        }
        return buffer
    }

    private func grey(_ png: Data) throws -> [UInt16] {
        let source = try XCTUnwrap(CGImageSourceCreateWithData(png as CFData, nil))
        let image = try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil))
        XCTAssertEqual(image.bitsPerComponent, 16)
        let data = try XCTUnwrap(image.dataProvider?.data) as Data
        let isLittle = image.bitmapInfo.contains(.byteOrder16Little)
        return (0..<image.width * image.height).map { i in
            let at = i / image.width * image.bytesPerRow + i % image.width * 2
            return isLittle ? UInt16(data[at]) | UInt16(data[at + 1]) << 8 : UInt16(data[at]) << 8 | UInt16(data[at + 1])
        }
    }
}
