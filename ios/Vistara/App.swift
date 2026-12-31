import SceneKit
import SwiftUI

@main
struct VistaraApp: App {
    @UIApplicationDelegateAdaptor private var orientation: Orientation
    @StateObject private var settings = Settings()
    @State private var link = StudioLink()
    @Environment(\.scenePhase) private var phase

    init() { ScanFolder.recover() }

    var body: some Scene {
        WindowGroup {
            HomeView()
                .environmentObject(settings)
                .environment(link)
                .environment(\.locale, settings.locale)
                .tint(.vistara)
                .onChange(of: phase, initial: true) { _, now in
                    MyHome.shared.recover(link, settings)
                    if now == .active, !MyHome.shared.isOpen { link.open() } else if now == .background { link.pause() }
                }
        }
    }
}

extension Color {
    static let vistara = Color(red: 2 / 255, green: 132 / 255, blue: 199 / 255)
}

/// The list of scans, or how to begin if there are none.
struct HomeView: View {
    var way = Way.best
    var root = ScanFolder.root
    var home = MyHome.shared
    var arrivals = Arrivals.shared

    @EnvironmentObject private var settings: Settings
    @Environment(StudioLink.self) private var link
    @State private var isPairing = false
    @State private var scans: [ScanFolder] = []
    @State private var path: [ScanFolder] = []
    @State private var flow: Flow?
    @State private var isPicking = false
    @AppStorage("guide.seen") private var hasSeenGuide = false
    @State private var showSettings = false
    @State private var toDelete: ScanFolder?
    @State private var showsNews = false
    /// What the news lead to, once they are off the screen.
    @State private var goesOn = false

    /// What covers the list: the guide and then the camera, or the camera at once.
    private enum Flow: Identifiable {
        case guide, camera
        var id: Self { self }
    }

    static let sample = ScanFolder(url: Bundle.main.url(forResource: "flat-scan", withExtension: nil)!)

    var body: some View {
        NavigationStack(path: $path) {
            List {
                if home.isBuiltIn, home.hasProject || !link.paired.isEmpty || arrivals.ready > 0 {
                    Section {
                        MyHomeRow(home: home, isPaired: !link.paired.isEmpty, ready: arrivals.ready, action: openHome)
                    }
                }
                Section {
                    if scans.isEmpty { Beginning() }
                    ForEach(scans) { folder in
                        NavigationLink(value: folder) { ScanRow(folder: folder) }
                            .swipeActions {
                                Button(settings.text("scan.delete")) { toDelete = folder }.tint(.red)
                            }
                    }
                }
                Section { NavigationLink(value: Self.sample) { ScanRow(folder: Self.sample) } }
            }
            .navigationTitle(settings.text("scans.title"))
            .navigationDestination(for: ScanFolder.self) { folder in
                ScanDetail(folder: folder, onDelete: { delete(folder) })
            }
            .toolbar {
                ToolbarItem(placement: .topBarLeading) { Button(settings.text("guide.title")) { flow = .guide } }
                ToolbarItem(placement: .topBarTrailing) {
                    Button { showSettings = true } label: { Image(systemName: "gearshape") }
                        .accessibilityLabel(settings.text("settings.title"))
                }
            }
            .safeAreaInset(edge: .bottom) {
                VStack(spacing: 4) {
                    if way != nil { BigButton(settings.text("scan.new")) { flow = hasSeenGuide ? .camera : .guide } }
                    Button { isPicking = true } label: { Text(settings.text("pick.title")).frame(maxWidth: .infinity, minHeight: 44) }
                }
                .padding([.horizontal, .top]).background(.bar)
            }
        }
        .onAppear {
            scans = ScanFolder.all(in: root)
            arrivals.look()
        }
        .onOpenURL { arrivals.take($0) }
        .sheet(isPresented: $showsNews) {
            arrivals.heard()
            if goesOn { openHome() }
            goesOn = false
        } content: {
            ArrivalView(news: arrivals.news ?? .init(), isPaired: !link.paired.isEmpty, hasProject: home.hasProject) {
                goesOn = true
                showsNews = false
            } close: { showsNews = false }
        }
        .task(id: hasNewsToShow) { await showNews() }
        .sheet(isPresented: $showSettings) { SettingsView() }
        .sheet(isPresented: $isPairing) {
            if !link.paired.isEmpty { home.open(link, settings) }
        } content: { PairView(link) }
        .sheet(isPresented: $isPicking) {
            PickView { folder in
                isPicking = false
                show(folder)
            }
        }
        .fullScreenCover(item: $flow) { start in
            ScanFlow(way: way ?? .photos, isGuiding: start == .guide) { folder in
                flow = nil
                show(folder)
            }
        }
        .deleteDialog($toDelete, delete)
        .onChange(of: flow != nil || home.isOpen) { _, isAway in Builder.shared.wait(isAway) }
        .onChange(of: flow != nil) { _, isScanning in arrivals.isHeld = isScanning }
        .onChange(of: home.isOpen) { arrivals.look() }
    }

    private func openHome() {
        if link.paired.isEmpty { isPairing = true } else { home.open(link, settings) }
    }

    private var hasNewsToShow: Bool { arrivals.news != nil && flow == nil && !isPicking && !isPairing && !home.isOpen }

    /// Whoever comes from another app sees at once what became of the file, wherever this app was.
    private func showNews() async {
        guard hasNewsToShow, !showsNews else { return }
        (showSettings, path) = (false, [])
        // Only one sheet can be there at a time, and the one before needs a moment to go.
        guard (try? await Task.sleep(for: .milliseconds(700))) != nil else { return }
        showsNews = true
    }

    private func show(_ folder: ScanFolder?) {
        scans = ScanFolder.all(in: root)
        if let folder { path = [folder] }
    }

    private func delete(_ folder: ScanFolder) {
        link.forget(folder)
        Builder.shared.forget(folder)
        try? folder.delete()
        path = []
        scans = ScanFolder.all(in: root)
    }
}

/// What happens, for somebody who has no scan yet.
private struct Beginning: View {
    @EnvironmentObject private var settings: Settings

    private static let steps = [("iphone", "home.step.scan"), ("desktopcomputer", "home.step.send"), ("figure.walk", "home.step.walk")]
    @ScaledMetric(relativeTo: .title3) private var icon = 44

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            Text(settings.text("home.title")).font(.title2.bold()).accessibilityAddTraits(.isHeader)
            ForEach(Self.steps.indices, id: \.self) { index in
                HStack(spacing: 16) {
                    Image(systemName: Self.steps[index].0).font(.title2).foregroundStyle(.tint).frame(width: icon).accessibilityHidden(true)
                    Text("\(index + 1). " + settings.text(Self.steps[index].1)).font(.title3)
                }.accessibilityElement(children: .combine)
            }
        }.padding(.vertical, 12)
    }
}

extension View {
    func deleteDialog(_ folder: Binding<ScanFolder?>, _ delete: @escaping (ScanFolder) -> Void) -> some View {
        modifier(DeleteDialog(folder: folder, delete: delete))
    }
}

private struct DeleteDialog: ViewModifier {
    @EnvironmentObject private var settings: Settings
    @Binding var folder: ScanFolder?
    let delete: (ScanFolder) -> Void

    func body(content: Content) -> some View {
        content.alert(settings.text("scan.delete.ask"), isPresented: .init { folder != nil } set: { if !$0 { folder = nil } },
                      presenting: folder) { folder in
            Button(settings.text("scan.delete"), role: .destructive) { delete(folder) }
            Button(settings.text("scan.keep"), role: .cancel) {}
        }
    }
}

private struct ScanRow: View {
    let folder: ScanFolder
    @EnvironmentObject private var settings: Settings
    @Environment(StudioLink.self) private var link

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(folder.title(settings)).font(.headline)
            Text(summary).font(.subheadline).foregroundStyle(.secondary)
            if let state = link.states[folder.id] { SendingLabel(state: state).font(.subheadline) }
        }
        .padding(.vertical, 8)
        .accessibilityElement(children: .combine)
    }

    private var summary: String {
        guard let scan = try? folder.read() else { return settings.text("scan.unreadable") }
        let photos = settings.text("scan.photos", ["count": "\(scan.photos.count)"])
        return scan.isPhotos ? photos : settings.text("scan.rooms", ["count": "\(scan.rooms.count)"]) + " · " + photos
    }
}

extension ScanFolder {
    func title(_ settings: Settings) -> String {
        date?.formatted(.dateTime.day().month().year().hour().minute().locale(settings.locale)) ?? settings.text("scans.sample")
    }
}

/// The scan in 3D, with the size of every room.
struct ScanDetail: View {
    let folder: ScanFolder
    var builder = Builder.shared
    let onDelete: () -> Void

    /// The rooms as they really look take the place of the grey surface.
    enum Look: Hashable { case real, surface, rooms }

    @EnvironmentObject private var settings: Settings
    @State private var scan: Scan?
    @State private var mesh: Mesh?
    @State private var maps: [PhotoMap] = []
    @State private var scenes: [Look: SCNScene] = [:]
    @State private var look = Look.rooms
    @State private var isLoading = true
    @State private var toDelete: ScanFolder?
    @State private var showPrint = false
    @State private var report: BuildReport?

    private var isSample: Bool { folder == HomeView.sample }
    private var canPrint: Bool {
        guard let scan, !scan.isPhotos else { return false }
        return !scan.rooms.isEmpty || !(mesh?.faces.isEmpty ?? true)
    }

    var body: some View {
        content
            .navigationTitle(folder.title(settings))
            .navigationBarTitleDisplayMode(.inline)
            .safeAreaInset(edge: .bottom) {
                // Without scan.json the scan is not complete.
                if !isSample, scan != nil { SendBar(folder: folder) }
            }
            .toolbar {
                if canPrint {
                    Button { showPrint = true } label: { Image(systemName: "cube") }
                        .accessibilityLabel(settings.text("print.title"))
                }
                if !isSample {
                    ShareLink(item: folder, preview: SharePreview(folder.title(settings))) { Image(systemName: "square.and.arrow.up") }
                        .accessibilityLabel(settings.text("scan.share"))
                    Button(role: .destructive) { toDelete = folder } label: { Image(systemName: "trash") }
                        .accessibilityLabel(settings.text("scan.delete"))
                }
            }
            .sheet(isPresented: $showPrint) {
                if let scan {
                    PrintSheet(title: folder.title(settings), scan: scan, surface: mesh, initialUseSurface: look != .rooms)
                }
            }
            .deleteDialog($toDelete) { _ in onDelete() }
            .task { await load() }
            .onChange(of: builder.finished) { Task { await load() } }
    }

    @ViewBuilder private var content: some View {
        if let scan, scan.isPhotos { PhotosDetail(folder: folder, scan: scan, maps: maps) } else { model }
    }

    private var model: some View {
        VStack(spacing: 0) {
            Group {
                if let scene = scenes[look] {
                    RoomScene(scene: scene)
                } else if isLoading {
                    ProgressView()
                } else {
                    Text(settings.text(scan == nil ? "scan.unreadable" : "scan.nothing")).padding()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color(.secondarySystemBackground))

            List {
                if scenes.count > 1 {
                    Picker(settings.text("scan.view"), selection: $look) {
                        if scenes[.real] != nil { Text(settings.text("scan.view.real")).tag(Look.real) }
                        if scenes[.surface] != nil { Text(settings.text("scan.view.surface")).tag(Look.surface) }
                        if scenes[.rooms] != nil { Text(settings.text("scan.view.rooms")).tag(Look.rooms) }
                    }.pickerStyle(.segmented)
                }
                if let scan {
                    if !isSample, scan.canBuild {
                        BuildPanel(folder: folder, report: report, state: builder.state(of: folder)) { builder.start(folder) } stop: { builder.stop() } delete: {
                            folder.deleteBuilt()
                            Task { await load() }
                        }
                    }
                    ForEach(scan.rooms, id: \.id) { room in
                        VStack(alignment: .leading, spacing: 4) {
                            Text(room.name).font(.headline)
                            Text(size(of: room)).foregroundStyle(.secondary)
                        }.accessibilityElement(children: .combine)
                    }
                    Text(settings.text("scan.furniture", ["count": "\(scan.furniture.count)"]) + " · "
                        + settings.text("scan.photos", ["count": "\(scan.photos.count)"])).foregroundStyle(.secondary)
                }
            }
            .listStyle(.plain)
            .frame(maxHeight: 260)
        }
    }

    private func load() async {
        let folder = folder
        let (scan, mesh, maps, scenes, report) = await Task.detached(priority: .userInitiated) { () -> (Scan?, Mesh?, [PhotoMap], [Look: SCNScene], BuildReport?) in
            guard let scan = try? folder.read() else { return (nil, nil, [], [:], nil) }
            if scan.isPhotos { return (scan, nil, scan.photoMaps(folder.roomStarts), [:], nil) }
            var scenes: [Look: SCNScene] = [:]
            if !scan.rooms.isEmpty { scenes[.rooms] = RoomScene.rooms(scan) }
            let mesh = folder.readMesh()
            let built = folder.readBuilt()
            if let built { scenes[.real] = RoomScene.real(built) } else if let mesh, !mesh.faces.isEmpty { scenes[.surface] = RoomScene.surface(mesh) }
            return (scan, mesh, [], scenes, built?.report)
        }.value
        (self.scan, self.mesh, self.maps, self.scenes, self.report, isLoading) = (scan, mesh, maps, scenes, report, false)
        look = [.real, .surface, .rooms].first { scenes[$0] != nil } ?? .rooms
    }

    /// Along the longest wall, across it, and up.
    private func size(of room: Scan.Room) -> String {
        let wall = room.walls.max { $0.length < $1.length }
        let along = wall.map { ($0.end - $0.start) / $0.length } ?? [1, 0]
        func extent(_ axis: SIMD2<Double>) -> Double {
            let places = room.floor.map { simd_dot($0, axis) }
            return places.max()! - places.min()!
        }
        return [extent(along), extent([-along.y, along.x]), room.height].map(settings.length).joined(separator: " × ")
    }
}

struct SettingsView: View {
    @EnvironmentObject private var settings: Settings
    @Environment(StudioLink.self) private var link
    @Environment(\.dismiss) private var dismiss
    @State private var isPairing = false

    var body: some View {
        NavigationStack {
            Form {
                Picker(settings.text("settings.language"), selection: $settings.language) {
                    ForEach(Language.allCases, id: \.self) { Text($0.name) }
                }
                Picker(settings.text("settings.units"), selection: $settings.units) {
                    ForEach(Units.allCases, id: \.self) { Text(settings.text("settings.units.\($0.rawValue)")) }
                }
                Section { Toggle(settings.text("settings.axes"), isOn: $settings.showsAxes) }
                Section(settings.text("link.title")) {
                    ForEach(link.paired) { PairedRow(studio: $0) }
                    Button(settings.text("link.pair")) { isPairing = true }
                }
            }
            .pickerStyle(.inline)
            .sheet(isPresented: $isPairing) { PairView(link) }
            .navigationTitle(settings.text("settings.title"))
            .toolbar { Button(settings.text("settings.done")) { dismiss() } }
        }
    }
}
