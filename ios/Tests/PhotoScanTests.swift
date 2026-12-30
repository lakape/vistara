import ImageIO
import simd
import SwiftUI
import UniformTypeIdentifiers
import XCTest
@testable import Vistara

final class PhotoScanTests: XCTestCase {
    private var root: URL!

    override func setUpWithError() throws {
        root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    // MARK: Files

    /// What an iPhone without LiDAR writes, also if the app dies before the scan is finished.
    func testInterruptedPhotoScanIsComplete() throws {
        let folder = try ScanFolder.create(in: root)
        let frames = (1...3).map { Self.frame(number: $0) }
        for frame in frames {
            XCTAssertTrue(frame.isValid)
            try folder.add(frame, photo: Data([1]), depth: nil)
        }
        XCTAssertThrowsError(try folder.read())

        ScanFolder.recover(in: root)
        let scan = try folder.read()
        XCTAssertEqual(scan, Scan(id: folder.id, frames: frames))
        XCTAssertTrue(scan.isPhotos)
        XCTAssertEqual(Outgoing.files(of: scan), ["photos/0001.jpg", "photos/0002.jpg", "photos/0003.jpg", "scan.json"])
        XCTAssertNoThrow(try Outgoing(folder))
        XCTAssertEqual(try Scan.read(scan.data()), scan)

        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: scan.data()) as? [String: Any])
        XCTAssertEqual(json["hasMesh"] as? Bool, false)
        XCTAssertEqual((json["rooms"] as? [Any])?.count, 0)
        XCTAssertEqual((json["furniture"] as? [Any])?.count, 0)
        XCTAssertNil(json["loose"])
        let first = try XCTUnwrap((json["frames"] as? [[String: Any]])?.first)
        XCTAssertEqual(Set(first.keys), ["photo", "position", "rotation", "width", "height", "focal", "center", "exposure", "iso", "kelvin"])
    }

    func testRoomStartsStayOnTheIPhone() throws {
        let folder = try ScanFolder.create(in: root)
        try folder.save(roomStarts: ["photos/0001.jpg"])
        try folder.add(Self.frame(number: 1), photo: Data([1]), depth: nil)
        try folder.finish()
        XCTAssertEqual(try Outgoing(folder).offer.files.map(\.name), ["photos/0001.jpg", "scan.json"])

        // The names of the files are plain text in a ZIP.
        let shared = try Data(contentsOf: folder.zip())
        for name in ["photos/0001.jpg", "scan.json"] { XCTAssertNotNil(shared.range(of: Data("\(folder.id)/\(name)".utf8)), name) }
        XCTAssertNil(shared.range(of: Data("rooms.json".utf8)))
        XCTAssertEqual(folder.roomStarts, ["photos/0001.jpg"], "the scan itself keeps them")
    }

    func testLoosePhotosBecomeAScan() async throws {
        let large = try XCTUnwrap(picture(.heic, width: 5000) ?? picture(.tiff, width: 5000))
        XCTAssertEqual(try focalLength(large), 26, "the picture to begin with")
        let photos = [try picture(.jpeg), Data("no picture".utf8), nil, large]
        let made = try await ScanFolder.gather(photos.count, in: root) { photos[$0] }
        let folder = try XCTUnwrap(made)
        let scan = try folder.read()
        XCTAssertEqual(scan, Scan(id: folder.id, loose: ["photos/0001.jpg", "photos/0004.jpg"]))
        XCTAssertTrue(scan.isPhotos)
        XCTAssertEqual(scan.valid(), scan)
        XCTAssertEqual(try Scan.read(scan.data()), scan)
        XCTAssertEqual(Outgoing.files(of: scan), ["photos/0001.jpg", "photos/0004.jpg", "scan.json"])
        XCTAssertEqual(try Outgoing(folder).offer.files.map(\.name), ["photos/0001.jpg", "photos/0004.jpg", "scan.json"])

        XCTAssertEqual(try Data(contentsOf: folder.url.appending(path: "photos/0001.jpg")), photos[0], "a JPEG stays as it is")
        for name in scan.photos {
            let source = try XCTUnwrap(CGImageSourceCreateWithURL(folder.url.appending(path: name) as CFURL, nil))
            XCTAssertEqual(CGImageSourceGetType(source) as String?, UTType.jpeg.identifier)
            XCTAssertLessThanOrEqual(try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil)).width, 4096)
            XCTAssertEqual(try focalLength(Data(contentsOf: folder.url.appending(path: name))), 26, name)
        }
    }

    func testPhotosThatCannotBeUsedLeaveNothing() async throws {
        let none = try await ScanFolder.gather(2, in: root) { _ in nil }
        XCTAssertNil(none)
        let folder = root!
        let task = Task { try await ScanFolder.gather(2, in: folder) { _ in withUnsafeCurrentTask { $0?.cancel() }; return nil } }
        let cancelled = await task.result
        XCTAssertThrowsError(try cancelled.get()) { XCTAssertTrue($0 is CancellationError) }
        XCTAssertEqual(ScanFolder.all(in: root), [])
    }

    func testNamesOutsideTheFormatAreDropped() {
        let scan = Scan(id: "x", loose: ["photos/a-1.jpg", "photos/a-1.jpg", "photos/A.jpg", "../photos/b.jpg", "photos/b.jpg\n"])
        XCTAssertEqual(scan.valid().loose, ["photos/a-1.jpg"])
    }

    func testPhotosAreShownTheRightWayUp() {
        var frame = Self.frame(number: 1)
        XCTAssertEqual(frame.upright, .right, "held upright")
        frame.rotation = [0, 0, 0, 1]
        XCTAssertEqual(frame.upright, .up)
        frame.rotation = [0, 0, 1, 0]
        XCTAssertEqual(frame.upright, .down)
    }

    // MARK: Hints

    func testAHintStaysReadable() {
        var line = HintLine()
        XCTAssertNil(line.show(nil, at: 10))
        XCTAssertEqual(line.show(.slower, at: 10.1), .slower)
        XCTAssertEqual(line.show(nil, at: 10.2), .slower)
        XCTAssertEqual(line.show(.light, at: 11.9), .slower)
        XCTAssertEqual(line.show(.light, at: 12.2), .light)
        XCTAssertEqual(line.show(nil, at: 14.1), .light)
        XCTAssertNil(line.show(nil, at: 14.3))
    }

    func testAHintDoesNotFlicker() {
        var line = HintLine()
        _ = line.show(.light, at: 0)
        for tick in 1..<100 {
            XCTAssertEqual(line.show(tick % 5 == 0 ? .light : nil, at: Double(tick) / 10), .light)
        }
        var changes = 0
        var before = line.shown
        for tick in 100..<200 {
            let now = line.show(tick % 2 == 0 ? .light : .slower, at: Double(tick) / 10)
            if now != before { changes += 1 }
            before = now
        }
        XCTAssertLessThanOrEqual(changes, 5)
    }

    func testTheCoachSaysWhatHelpsMost() {
        var coach = Coach(needsSteps: true)
        XCTAssertEqual(coach.hint(.init(tracking: .starting), at: 0), .start)
        XCTAssertEqual(coach.hint(.init(brightness: 1000), at: 1), .walk)
        XCTAssertEqual(coach.hint(.init(brightness: 20), at: 1), .light)
        XCTAssertEqual(coach.hint(.init(tracking: .fast), at: 2), .slower)
        XCTAssertEqual(coach.hint(.init(tracking: .plain, brightness: 1000), at: 3), .plain)
        XCTAssertEqual(coach.hint(.init(tracking: .plain, brightness: 20), at: 3), .light)
        XCTAssertEqual(coach.hint(.init(tracking: .plain), at: 7), .back)

        // Turning on the spot, then walking on.
        for i in 0..<5 { coach.took(Self.pose(x: 0, tilt: 0), at: 10 + Double(i)) }
        XCTAssertEqual(coach.hint(.init(), at: 15), .sideways)
        for i in 1...20 { coach.took(Self.pose(x: Float(i) * 0.25, tilt: 0), at: 15 + Double(i)) }
        XCTAssertEqual(coach.hint(.init(), at: 35), .ceiling)
        coach.took(Self.pose(x: 5.5, tilt: .pi / 6), at: 36)
        XCTAssertNil(coach.hint(.init(), at: 37))
        XCTAssertNil(coach.hint(.init(isTooFast: true), at: 38))
        XCTAssertEqual(coach.hint(.init(isTooFast: true), at: 39), .slower)
        XCTAssertEqual(coach.hint(.init(), at: 50), .walk)

        coach.startRoom()
        XCTAssertEqual(coach.hint(.init(), at: 51), .walk, "a new room")
        XCTAssertEqual(coach.trouble(.init(tracking: .lost), at: 52), .back)
    }

    func testDistanceIsOnlyAHintWithLidar() {
        var coach = Coach(needsSteps: false)
        for i in 0..<5 { coach.took(Self.pose(x: 0, tilt: 0), at: Double(i)) }
        XCTAssertNil(coach.hint(.init(), at: 5), "turning is fine with depth")
        XCTAssertEqual(coach.hint(.init(distance: 0.2), at: 5), .away)
        XCTAssertEqual(coach.hint(.init(distance: 4.9), at: 5), .closer)
        XCTAssertNil(coach.hint(.init(distance: 0), at: 5), "unknown")
    }

    func testEveryHintHasATextAndAPicture() {
        let settings = Settings()
        for hint in Hint.allCases {
            XCTAssertNotEqual(settings.text(hint.rawValue), hint.rawValue)
            XCTAssertNotNil(UIImage(systemName: hint.image), hint.image)
        }
    }

    // MARK: Helpers

    /// An iPhone that is held upright: the right side of its sensor points down.
    static func pose(x: Float, tilt: Float) -> simd_float4x4 {
        var move = matrix_identity_float4x4
        move.columns.3 = [x, 1.5, 0, 1]
        return move * simd_float4x4(simd_quatf(angle: tilt, axis: [1, 0, 0])) * simd_float4x4(simd_quatf(angle: -.pi / 2, axis: [0, 0, 1]))
    }

    static func frame(number: Int) -> Scan.Frame {
        let intrinsics = simd_float3x3([1450, 0, 0], [0, 1450, 0], [960, 720, 1])
        return Scan.Frame(photo: String(format: "photos/%04d.jpg", number), depth: nil, pose: pose(x: Float(number) * 0.25, tilt: 0),
                          width: 1920, height: 1440, intrinsics: intrinsics, exposure: 0.01, iso: 200, kelvin: 4000)
    }

    /// An invented picture with the focal length a camera would write. Nil if this computer cannot write the format.
    private func picture(_ type: UTType, width: CGFloat = 64) throws -> Data? {
        let size = CGSize(width: width, height: 64)
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        let image = UIGraphicsImageRenderer(size: size, format: format).image {
            UIColor.orange.setFill()
            $0.fill(CGRect(origin: .zero, size: size))
        }
        let data = NSMutableData()
        guard let target = CGImageDestinationCreateWithData(data, type.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(target, try XCTUnwrap(image.cgImage), [kCGImagePropertyExifDictionary: [kCGImagePropertyExifFocalLenIn35mmFilm: 26]] as CFDictionary)
        return CGImageDestinationFinalize(target) ? data as Data : nil
    }

    private func focalLength(_ photo: Data) throws -> Int? {
        let source = try XCTUnwrap(CGImageSourceCreateWithData(photo as CFData, nil))
        let all = try XCTUnwrap(CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any])
        return (all[kCGImagePropertyExifDictionary] as? [CFString: Any])?[kCGImagePropertyExifFocalLenIn35mmFilm] as? Int
    }
}
