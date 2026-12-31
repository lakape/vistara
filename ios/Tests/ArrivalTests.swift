import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import Vistara

/// Files from other apps. Each one arrives once and without what the camera wrote into it, or the user hears why not and nothing stays.
@MainActor
final class ArrivalTests: XCTestCase {
    private var root: URL!
    private var folder: HomeFolder!
    private var copies: URL { root.appending(path: "Inbox") }
    private static let files = FileManager.default

    override func setUpWithError() throws {
        root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        folder = HomeFolder(url: root.appending(path: "home"))
        try Self.files.createDirectory(at: copies, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws { try? Self.files.removeItem(at: root) }

    private func arrivals(isBuiltIn: Bool = true) -> Arrivals {
        Arrivals(MyHome(folder: folder, isBuiltIn: isBuiltIn), door: Door(folder, copies: copies))
    }

    func testAPhotoArrivesOnceUprightAndWithoutThePlace() async throws {
        for type in [UTType.jpeg, .heic] {
            let photo = root.appending(path: "Invented chair, 2.\(type.preferredFilenameExtension!)")
            try picture(width: 3000, height: 1500, type).write(to: photo)
            let before = try Data(contentsOf: photo)
            let arrivals = arrivals()
            await arrivals.take(photo)?.value
            await arrivals.look().value
            XCTAssertEqual(arrivals.news, .init(ready: 1))
            XCTAssertEqual(arrivals.ready, 1)

            let file = try XCTUnwrap(arrived().first)
            XCTAssertEqual(try arrived().count, 1)
            XCTAssertEqual(file.lastPathComponent, "Invented chair  2.jpg")
            XCTAssertTrue(file.deletingLastPathComponent().lastPathComponent.hasSuffix("-piece"))
            let about = try about(file)
            XCTAssertEqual([about[kCGImagePropertyPixelWidth] as? Int, about[kCGImagePropertyPixelHeight] as? Int], [1024, 2048])
            XCTAssertNil(about[kCGImagePropertyGPSDictionary])
            let bytes = try Data(contentsOf: file)
            for word in ["Exif", "Invented camera", "http://ns.adobe.com"] { XCTAssertNil(bytes.range(of: Data(word.utf8)), word) }
            // The file of the other app stays as it is.
            XCTAssertEqual(try Data(contentsOf: photo), before)
            try nothingStays()
            try Self.files.removeItem(at: folder.inbox)
        }
    }

    func testAClearPictureStaysClearAndASmallOneSmall() async throws {
        let png = root.appending(path: "lamp.png")
        try picture(width: 40, height: 20, .png, isClear: true).write(to: png)
        let webp = root.appending(path: "vase.webp")
        try Self.webp.write(to: webp)
        let arrivals = arrivals()
        arrivals.take(png)
        await arrivals.take(webp)?.value
        XCTAssertEqual(arrivals.news, .init(ready: 2))
        XCTAssertEqual(try arrived().map(\.lastPathComponent), ["lamp.png", "vase.jpg"])
        let about = try about(arrived()[0])
        XCTAssertEqual(about[kCGImagePropertyHasAlpha] as? Bool, true)
        XCTAssertEqual(about[kCGImagePropertyPixelHeight] as? Int, 40)
        XCTAssertNil(about[kCGImagePropertyGPSDictionary])
    }

    /// iOS makes a copy for this app if the other one does not lend its own file.
    func testAModelArrivesAsItIsAndTheCopyOfIOSIsGone() async throws {
        let file = copies.appending(path: "sofa.glb")
        try Self.model.write(to: file)
        await arrivals().take(file)?.value
        XCTAssertEqual(try arrived().map(\.lastPathComponent), ["sofa.glb"])
        XCTAssertEqual(try Data(contentsOf: arrived()[0]), Self.model)
        XCTAssertFalse(Self.files.fileExists(atPath: copies.path))
        try nothingStays()
    }

    func testWhatIsBrokenOrTooLargeIsRefused() async throws {
        var broken = [("text.jpg", Data("No picture".utf8)), ("half.glb", Self.model.prefix(16)), ("empty.png", Data())]
        for type in [UTType.jpeg, .png, .heic] {
            let photo = try picture(width: 800, height: 600, type)
            broken.append(("half.\(type.preferredFilenameExtension!)", photo.prefix(photo.count / 2)))
        }
        broken.append(("half.webp", Self.webp.prefix(30)))
        for (name, data) in broken {
            let file = copies.appending(path: name)
            try Self.files.createDirectory(at: copies, withIntermediateDirectories: true)
            try data.write(to: file)
            let arrivals = arrivals()
            await arrivals.take(file)?.value
            XCTAssertEqual(arrivals.news, .init(refusal: .unknown), name)
            XCTAssertEqual(try arrived(), [], name)
            XCTAssertFalse(Self.files.fileExists(atPath: file.path), name)
            try nothingStays()
        }
        let large = root.appending(path: "large.glb")
        try Self.model.write(to: large)
        let handle = try FileHandle(forWritingTo: large)
        try handle.truncate(atOffset: 256 << 20 + 1)
        try handle.close()
        let arrivals = arrivals()
        await arrivals.take(large)?.value
        XCTAssertEqual(arrivals.news, .init(refusal: .tooLarge))
        XCTAssertEqual(try arrived(), [])
        try nothingStays()
    }

    func testAFileWaitsForTheScanAndForTheNextStart() async throws {
        let file = root.appending(path: "table.glb")
        try Self.model.write(to: file)
        let scanning = arrivals()
        scanning.isHeld = true
        await scanning.take(file)?.value
        XCTAssertNil(scanning.news)
        XCTAssertEqual(try arrived(), [])
        // This one has ended the app the last time.
        let deadly = folder.url.appending(path: "trying/1")
        try Self.files.createDirectory(at: deadly, withIntermediateDirectories: true)
        try Self.model.write(to: deadly.appending(path: "deadly"))

        let next = arrivals()
        await next.look().value
        XCTAssertEqual(next.news, .init(ready: 1))
        XCTAssertEqual(try arrived().map(\.lastPathComponent), ["table.glb"])
        try nothingStays()
    }

    func testWithoutTheHomeNothingIsKept() async throws {
        let file = copies.appending(path: "bed.glb")
        try Self.model.write(to: file)
        let arrivals = arrivals(isBuiltIn: false)
        await arrivals.take(file)?.value
        XCTAssertEqual(arrivals.news, .init(refusal: .noHome))
        XCTAssertFalse(Self.files.fileExists(atPath: file.path))
        XCTAssertEqual(try arrived(), [])
    }

    /// Otherwise the app is not in the share menu.
    func testIOSKnowsWhatTheAppOpens() throws {
        XCTAssertEqual(UTType(filenameExtension: "glb")?.identifier, "org.khronos.glb")
        let opened = try XCTUnwrap(Bundle.main.object(forInfoDictionaryKey: "CFBundleDocumentTypes") as? [[String: Any]])
            .flatMap { $0["LSItemContentTypes"] as? [String] ?? [] }.compactMap { UTType($0) }
        for ending in ["glb", "jpg", "png", "heic", "webp"] {
            let type = try XCTUnwrap(UTType(filenameExtension: ending))
            XCTAssertTrue(opened.contains { type.conforms(to: $0) }, ending)
        }
    }

    // MARK: Invented files

    private static let webp = Data(base64Encoded: "UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA")!

    /// The head of a binary glTF and an empty scene.
    private static let model: Data = {
        let scene = Data(#"{"asset":{"version":"2.0"}} "#.utf8)
        func number(_ value: Int) -> Data { withUnsafeBytes(of: UInt32(value).littleEndian) { Data($0) } }
        return Data("glTF".utf8) + number(2) + number(20 + scene.count) + number(scene.count) + Data("JSON".utf8) + scene
    }()

    /// Lies on its side, and knows where and with what it was taken.
    private func picture(width: Int, height: Int, _ type: UTType, isClear: Bool = false) throws -> Data {
        let canvas = try XCTUnwrap(CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                             bitmapInfo: (isClear ? CGImageAlphaInfo.premultipliedLast : .noneSkipLast).rawValue))
        canvas.setFillColor(red: 0.6, green: 0.3, blue: 0.1, alpha: 1)
        canvas.fill(CGRect(x: 0, y: 0, width: width / 2, height: height))
        let data = NSMutableData()
        let target = try XCTUnwrap(CGImageDestinationCreateWithData(data, type.identifier as CFString, 1, nil))
        let place: [CFString: Any] = [kCGImagePropertyGPSLatitude: 12.5, kCGImagePropertyGPSLatitudeRef: "N", kCGImagePropertyGPSLongitude: 34.5, kCGImagePropertyGPSLongitudeRef: "E"]
        CGImageDestinationAddImage(target, try XCTUnwrap(canvas.makeImage()), [
            kCGImagePropertyOrientation: 6, kCGImagePropertyGPSDictionary: place, kCGImagePropertyTIFFDictionary: [kCGImagePropertyTIFFModel: "Invented camera"],
        ] as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(target))
        return data as Data
    }

    private func about(_ file: URL) throws -> [CFString: Any] {
        let source = try XCTUnwrap(CGImageSourceCreateWithURL(file as CFURL, nil))
        return try XCTUnwrap(CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any])
    }

    /// What Inbox.cs finds, in its order.
    private func arrived() throws -> [URL] {
        try names(in: folder.inbox).flatMap { lot in
            let lot = folder.inbox.appending(path: lot)
            return try names(in: lot).map { lot.appending(path: $0) }
        }
    }

    private func nothingStays() throws {
        for name in ["waiting", "trying"] { XCTAssertEqual(try names(in: folder.url.appending(path: name)), [], name) }
    }

    private func names(in folder: URL) throws -> [String] {
        Self.files.fileExists(atPath: folder.path) ? try Self.files.contentsOfDirectory(atPath: folder.path).sorted() : []
    }
}
