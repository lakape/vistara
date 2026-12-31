import SwiftUI
import XCTest
@testable import Vistara

/// Draws the screens without a camera. With `VISTARA_SCREENSHOTS` set to a folder, the pictures are kept there. Every room in them is invented.
@MainActor
final class ScreenTests: XCTestCase {
    private struct Look {
        var language = Language.en
        var isDark = false
        var size = UIContentSizeCategory.large
    }

    private static let german = Look(language: .de)
    private static let dark = Look(isDark: true)
    /// The size of letters that somebody with weak eyes chooses.
    private static let large = Look(language: .de, size: .accessibilityLarge)

    func testGuide() async throws {
        for page in 0..<3 {
            try await draw("guide-\(page + 1)", GuideView(way: .rooms, page: page, onStart: {}, onClose: {}))
        }
        try await draw("guide-2-photos", GuideView(way: .photos, page: 1, onStart: {}, onClose: {}))
        try await draw("guide-2-photos-de-large", Self.large, GuideView(way: .photos, page: 1, onStart: {}, onClose: {}))
        try await draw("guide-1-dark", Self.dark, GuideView(way: .rooms, page: 0, onStart: {}, onClose: {}))
    }

    func testHome() async throws {
        let root = try folder()
        let home = HomeView(way: .rooms, root: root)
        try await draw("home-empty", home)
        try await draw("home-empty-de", Self.german, home)
        try await draw("home-empty-dark", Self.dark, home)
        try await draw("home-empty-de-large", Self.large, home)
        _ = try photoScan(in: root)
        _ = try roomScan(in: root)
        try await draw("home-scans", home)
    }

    /// With a copy of a project, but without a Studio.
    func testMyHome() async throws {
        let folder = HomeFolder(url: try folder())
        let project = folder.url.appending(path: "projects/invented")
        try FileManager.default.createDirectory(at: project, withIntermediateDirectories: true)
        try Data("{}".utf8).write(to: project.appending(path: "sync.json"))
        let home = HomeView(way: .rooms, root: try self.folder(), home: MyHome(folder: folder, isBuiltIn: true))
        try await draw("my-home", home)
        try await draw("my-home-dark", Self.dark, home)
        try await draw("my-home-de-large", Self.large, home)
    }

    /// Another app has shared something.
    func testFurnitureFromOtherApps() async throws {
        func screen(_ news: Arrivals.News, isPaired: Bool = true, hasProject: Bool = true) -> some View {
            ArrivalView(news: news, isPaired: isPaired, hasProject: hasProject, go: {}, close: {})
        }
        try await draw("share-ready", screen(.init(ready: 1)))
        try await draw("share-ready-de", Self.german, screen(.init(ready: 1)))
        try await draw("share-ready-dark", Self.dark, screen(.init(ready: 1)))
        try await draw("share-first-de-large", Self.large, screen(.init(ready: 1), hasProject: false))
        try await draw("share-pair", screen(.init(ready: 1), isPaired: false, hasProject: false))
        try await draw("share-pair-de-large", Self.large, screen(.init(ready: 1), isPaired: false, hasProject: false))
        try await draw("share-refused", screen(.init(refusal: .unknown)))
        try await draw("share-some", screen(.init(ready: 2, refusal: .tooLarge)))

        let folder = HomeFolder(url: try folder())
        try FileManager.default.createDirectory(at: folder.inbox.appending(path: "1-piece"), withIntermediateDirectories: true)
        let home = MyHome(folder: folder, isBuiltIn: true)
        func start(_ news: Arrivals.News?) throws -> some View {
            HomeView(way: .rooms, root: try self.folder(), home: home, arrivals: Arrivals(home, news: news))
        }
        try await draw("share-later", start(nil))
        try await draw("share-arrives", start(.init(ready: 1)))
    }

    func testScan() async throws {
        func screen(_ way: Way, _ change: (inout ScanState) -> Void) -> some View {
            var state = ScanState(way: way)
            change(&state)
            return ScanScreen(state: state, isAlmostEmpty: { false }, act: { _ in }) { Room(offset: 0) }
        }
        let walk = PhotoMapTests.walk()
        let some = PhotoMap(Array(walk.prefix(34)))
        let photos = screen(.photos) { ($0.photos, $0.roomPhotos, $0.hint, $0.map) = (94, 34, .sideways, some) }
        try await draw("scan-photos", photos)
        try await draw("scan-photos-de", Self.german, photos)
        try await draw("scan-photos-dark", Self.dark, photos)
        try await draw("scan-photos-de-large", Self.large, screen(.photos) { ($0.photos, $0.roomPhotos, $0.hint) = (94, 34, .back)
            $0.map = some
        })
        try await draw("scan-photos-enough", screen(.photos) { ($0.photos, $0.roomPhotos, $0.map) = (64, 64, PhotoMap(walk)) })
        let open = PhotoMap(PhotoMapTests.walk { !(1...3).contains($0) } + walk.prefix(20))
        try await draw("scan-photos-open", screen(.photos) { ($0.photos, $0.roomPhotos, $0.map) = (64, 64, open) })
        try await draw("scan-rooms", screen(.rooms) { ($0.photos, $0.hint) = (41, .slower) })
        let done = screen(.photos) { ($0.stage, $0.photos, $0.roomPhotos, $0.roomCount) = (.roomDone, 72, 72, 1) }
        try await draw("scan-room-done", done)
        try await draw("scan-room-done-de-large", Self.large, done)
    }

    func testPhotosOfTheLibrary() async throws {
        func screen(_ stage: PickScreen.Stage) -> PickScreen { PickScreen(stage: stage, choose: {}, use: {}, close: {}) }
        try await draw("pick", screen(.choosing))
        try await draw("pick-de-large", Self.large, screen(.choosing))
        try await draw("pick-few", screen(.few(12)))
        try await draw("pick-reading", screen(.reading(48, 80)))
    }

    func testDetail() async throws {
        let root = try folder()
        let photos = try photoScan(in: root)
        func detail(_ folder: ScanFolder) -> some View { NavigationStack { ScanDetail(folder: folder, onDelete: {}) } }
        try await draw("detail-photos", detail(photos))
        try await draw("detail-photos-de", Self.german, detail(photos))
        try await draw("detail-photos-dark", Self.dark, detail(photos))
        try await draw("detail-photos-de-large", Self.large, detail(photos))
        try await draw("detail-photos-rooms", detail(photoScan(in: root, day: 1, rooms: [PhotoMapTests.walk(), PhotoMapTests.walk(around: [4.6, 0.4])])))
        try await draw("detail-rooms", detail(roomScan(in: root)))
    }

    /// The invented room before, while and after the iPhone builds it in 3D.
    func testBuild() async throws {
        let folder = try BuildTests.scan(in: folder())
        func detail(_ builder: Builder? = nil) -> some View { NavigationStack { ScanDetail(folder: folder, builder: builder ?? Builder(), onDelete: {}) } }
        try await draw("build-start", detail())
        try await draw("build-start-de-large", Self.large, detail())
        try await draw("build-running-de", Self.german, detail(Builder(folder, share: 0.42)))
        try await draw("build-running-slow", detail(Builder(folder, share: 0.42, isSlow: true)))
        await Builder().start(folder, BuildTests.coarse)?.value
        try await draw("build-done", detail())
        try await draw("build-done-dark", Self.dark, detail())
        try await draw("build-done-de", Self.german, detail())
        try await draw("build-done-de-large", Self.large, detail())
    }
    func testOnePhoto() async throws {
        let folder = try photoScan(in: folder())
        let shots = Shot.all(of: try folder.read(), in: folder)
        try await draw("photo", PhotoPager(shots: shots, at: shots[11].id, onClose: {}))
        try await draw("photo-dark", Self.dark, PhotoPager(shots: shots, at: shots[0].id, onClose: {}))
    }

    // MARK: Drawing

    private func draw(_ name: String, _ view: some View) async throws { try await draw(name, Look(), view) }

    private func draw(_ name: String, _ look: Look, _ view: some View) async throws {
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first)
        let settings = Settings()
        let before = settings.language
        settings.language = look.language
        defer { settings.language = before }
        let store = IdentityStore(service: "test-\(UUID().uuidString)")
        defer { store.delete() }
        let link = StudioLink(store: store, settings: try XCTUnwrap(UserDefaults(suiteName: "test-screens")))

        let window = UIWindow(windowScene: scene)
        window.overrideUserInterfaceStyle = look.isDark ? .dark : .light
        window.traitOverrides.preferredContentSizeCategory = look.size
        window.rootViewController = UIHostingController(rootView: view.environmentObject(settings).environment(link)
            .environment(\.locale, settings.locale).tint(.vistara))
        window.makeKeyAndVisible()
        defer { window.isHidden = true }
        try await Task.sleep(for: .milliseconds(1500))

        let image = UIGraphicsImageRenderer(bounds: window.bounds).image { _ in
            XCTAssertTrue(window.drawHierarchy(in: window.bounds, afterScreenUpdates: true), name)
        }
        guard let folder = ProcessInfo.processInfo.environment["VISTARA_SCREENSHOTS"] else { return }
        try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
        try XCTUnwrap(image.pngData()).write(to: URL(filePath: folder).appending(path: "\(name).png"))
    }

    // MARK: Invented scans

    private func folder() throws -> URL {
        let root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: root) }
        return root
    }

    /// One side of its only room is missing, unless other rooms are given.
    private func photoScan(in root: URL, day: Double = 0, rooms: [[PhotoMap.View]] = [PhotoMapTests.walk { !(0.3...2.6).contains($0) }]) throws -> ScanFolder {
        let folder = try ScanFolder.create(in: root, at: Date(timeIntervalSince1970: 1_800_000_000 + day * 86400))
        let frames = PhotoMapTests.frames(Array(rooms.joined()))
        try folder.save(roomStarts: rooms.indices.map { frames[rooms[..<$0].joined().count].photo })
        for (index, frame) in frames.enumerated() {
            let drawing = ImageRenderer(content: Room(offset: CGFloat(index % 12) * 24 - 130, hue: Double(index) / Double(frames.count))
                .frame(width: 360, height: 480))
            let image = try XCTUnwrap(drawing.cgImage)
            // Like the sensor sees it, on its side.
            let turned = UIGraphicsImageRenderer(size: CGSize(width: 480, height: 360)).image { _ in
                UIImage(cgImage: image, scale: 1, orientation: .left).draw(in: CGRect(x: 0, y: 0, width: 480, height: 360))
            }
            try folder.add(frame, photo: XCTUnwrap(turned.jpegData(compressionQuality: 0.8)), depth: nil)
        }
        try folder.finish()
        return folder
    }

    /// The invented sample as if it had been recorded here.
    private func roomScan(in root: URL) throws -> ScanFolder {
        let folder = ScanFolder(url: root.appending(path: "20270116-101500"))
        try FileManager.default.copyItem(at: HomeView.sample.url, to: folder.url)
        return folder
    }
}

/// A drawing of a room in place of the camera.
private struct Room: View {
    let offset: CGFloat
    var hue = 0.4

    var body: some View {
        VStack(spacing: 0) {
            Color(red: 0.86, green: 0.84, blue: 0.79)
            Color(red: 0.62, green: 0.49, blue: 0.36).frame(height: 170)
        }
        .overlay(alignment: .bottom) {
            HStack(alignment: .bottom, spacing: 30) {
                RoundedRectangle(cornerRadius: 4).fill(Color(red: 0.45, green: 0.62, blue: 0.72)).frame(width: 110, height: 130)
                    .padding(6).background(.white).padding(.bottom, 130)
                RoundedRectangle(cornerRadius: 18).fill(Color(hue: hue, saturation: 0.35, brightness: 0.5)).frame(width: 200, height: 90)
                Rectangle().fill(Color(red: 0.5, green: 0.36, blue: 0.24)).frame(width: 90, height: 240)
            }
            .fixedSize().offset(x: offset, y: -110)
        }
        .clipped()
    }
}
