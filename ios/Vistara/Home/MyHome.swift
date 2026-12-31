import Observation
import SwiftUI

/// Opens the project of the Studio in the part made with Unity, and comes back from there. Both parts use the key of this iPhone,
/// and a Studio only keeps one connection for it, so this app is quiet meanwhile.
@MainActor @Observable
final class MyHome {
    static let shared = MyHome()

    let folder: HomeFolder
    let isBuiltIn: Bool
    /// From the tap until the scans are back.
    private(set) var isOpen = false
    private(set) var hasFailed = false
    private(set) var hasProject: Bool

    private var scout: Scout?
    private var leaving: NSObjectProtocol?
    /// What the home was opened with.
    private var parts: (link: StudioLink, settings: Settings)?

    init(folder: HomeFolder = .standard, isBuiltIn: Bool = UnityPart.isBuiltIn) {
        (self.folder, self.isBuiltIn, hasProject) = (folder, isBuiltIn, folder.hasProject)
    }

    func open(_ link: StudioLink, _ settings: Settings) {
        guard isBuiltIn, !isOpen else { return }
        (isOpen, hasFailed, parts) = (true, false, (link, settings))
        link.pause()
        Task {
            // Unity keeps this thread busy while it starts, so what says that has to be drawn before.
            try? await Task.sleep(for: .milliseconds(100))
            start(link, settings)
        }
    }

    private func start(_ link: StudioLink, _ settings: Settings) {
        do {
            let me = try link.identity()
            try folder.lend(me)
            settings.lend()
            scout = Scout(me, folder)
            scout?.start()
        } catch { return back(failed: true) }
        // Door.mm says this.
        leaving = NotificationCenter.default.addObserver(forName: .init("VistaraLeave"), object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.leave() }
        }
        guard UnityPart.shared.start() else { return back(failed: true) }
        Self.window?.accessibilityElementsHidden = true
    }

    private func leave() {
        // A second tap can still be on its way.
        guard leaving != nil else { return }
        stopListening()
        UnityPart.shared.stop { [weak self] in self?.back() }
    }

    private func stopListening() {
        leaving.map(NotificationCenter.default.removeObserver)
        leaving = nil
    }

    private func back(failed: Bool = false) {
        stopListening()
        scout?.stop()
        scout = nil
        if let (link, settings) = parts {
            takeBack(link, settings)
            if UIApplication.shared.applicationState != .background { link.open() }
        }
        (isOpen, hasFailed, parts) = (false, failed, nil)
        Self.window?.accessibilityElementsHidden = false
        Self.window?.makeKeyAndVisible()
        Self.window?.rootViewController?.setNeedsUpdateOfSupportedInterfaceOrientations()
    }

    /// The one with the scans, which stays below the home. VoiceOver must not read it meanwhile.
    private static var window: UIWindow? {
        UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.flatMap(\.windows)
            .first { $0 !== UnityPart.shared.window && $0.windowLevel == .normal }
    }

    /// When the app starts, in case it was ended while the home was open.
    func recover(_ link: StudioLink, _ settings: Settings) {
        if !isOpen, folder.isLent { takeBack(link, settings) }
    }

    private func takeBack(_ link: StudioLink, _ settings: Settings) {
        for studio in (try? folder.takeBack(try? link.identity())) ?? [] { try? link.add(studio) }
        settings.takeBack()
        hasProject = folder.hasProject
    }
}

/// Finds the Studio for the part made with Unity: iOS only lets its own search ask the whole network. That part tries what is written down here.
@MainActor
final class Scout {
    private let me: Identity
    private let folder: HomeFolder
    private let finder = Finder()
    private var task: Task<Void, Never>?

    init(_ me: Identity, _ folder: HomeFolder) { (self.me, self.folder) = (me, folder) }

    func start() {
        let typed = me.paired.compactMap(\.address).last { Finder.endpoint($0) != nil }
        var written = typed
        if let typed { try? folder.write(address: typed) }
        task = Task { [me, folder, finder] in
            while !Task.isCancelled {
                finder.start()
                for await (_, socket) in Socket.open(finder.found) {
                    guard await Self.isMine(socket, me), let address = socket.address, !Task.isCancelled else { continue }
                    if address != written, (try? folder.write(address: address)) != nil { written = address }
                    break
                }
                await finder.wait(2)
            }
        }
    }

    func stop() {
        task?.cancel()
        finder.stop()
    }

    /// Leaves as soon as the other side has proved its key. It never hears who asked, so a connection that is open stays.
    static func isMine(_ socket: Socket, _ me: Identity) async -> Bool {
        guard let key = try? me.key() else { return false }
        var isMine = false
        _ = try? await socket.use {
            try await socket.within(5) {
                try await Frames.connect(socket, me: key, pairs: false) {
                    isMine = me.knows($0)
                    return false
                }
            }
        }
        return isMine
    }
}

/// The scans stay upright, the home turns with the iPhone. This wins over what Info.plist says.
final class Orientation: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication, supportedInterfaceOrientationsFor window: UIWindow?) -> UIInterfaceOrientationMask {
        guard let window, MyHome.shared.isOpen, window === UnityPart.shared.window || UnityPart.shared.window == nil else { return .portrait }
        return .allButUpsideDown
    }
}

/// The way into the home on the start page.
struct MyHomeRow: View {
    let home: MyHome
    let isPaired: Bool
    /// So many pieces from other apps wait for it.
    var ready = 0
    let action: () -> Void
    @EnvironmentObject private var settings: Settings
    @ScaledMetric(relativeTo: .title2) private var icon = 44

    var body: some View {
        Button(action: action) {
            HStack(spacing: 16) {
                Image(systemName: "house.fill").font(.title).foregroundStyle(.tint).frame(width: icon)
                VStack(alignment: .leading, spacing: 4) {
                    Text(settings.text("home.open")).font(.title3.bold()).foregroundStyle(Color.primary)
                    Text(settings.text(hint)).font(.subheadline).foregroundStyle(home.hasFailed ? Color.red : .secondary)
                }
                Spacer(minLength: 0)
                if home.isOpen { ProgressView() }
            }
            .padding(.vertical, 12)
            .contentShape(.rect)
        }
        .disabled(home.isOpen)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(settings.text("home.open"))
        .accessibilityValue(settings.text(hint))
        .accessibilityAddTraits(.isButton)
    }

    private var hint: String {
        home.hasFailed ? "home.open.failed" : home.isOpen ? "home.open.busy" : !isPaired ? "home.open.pair" : ready > 0 ? "home.open.ready" : "home.open.hint"
    }
}
