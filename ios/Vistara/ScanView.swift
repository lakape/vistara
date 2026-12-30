import AVFoundation
import RoomPlan
import SwiftUI

/// Everything between *New scan* and the finished scan. The guide comes first if somebody has not seen it yet.
struct ScanFlow: View {
    let way: Way
    @State var isGuiding: Bool
    let onClose: (ScanFolder?) -> Void

    @AppStorage("guide.seen") private var hasSeenGuide = false

    var body: some View {
        if isGuiding {
            GuideView(way: way) {
                hasSeenGuide = true
                isGuiding = false
            } onClose: { onClose(nil) }
        } else {
            ScanView(way: way, onClose: onClose)
        }
    }
}

/// Runs a scan and brings it on the screen.
struct ScanView: View {
    let way: Way
    let onClose: (ScanFolder?) -> Void

    @EnvironmentObject private var settings: Settings
    @Environment(\.scenePhase) private var phase
    @State private var recording: Recording?
    @State private var problem: String?

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            if let recording {
                ScanScreen(state: recording.state, isAlmostEmpty: { recording.isAlmostEmpty }, act: act) { Camera(view: recording.camera) }
            } else if let problem {
                VStack(spacing: 24) {
                    Text(settings.text(problem)).multilineTextAlignment(.center).foregroundStyle(.white)
                    if problem == "scan.camera.denied" {
                        BigButton(settings.text("scan.camera.open")) {
                            UIApplication.shared.open(URL(string: UIApplication.openSettingsURLString)!)
                        }
                    }
                    BigButton(settings.text("scan.close")) { onClose(nil) }
                }.padding()
            }
        }
        .task { await start() }
        .onChange(of: phase) { _, now in
            // The phone loses its place in the background, so the scan ends here and is saved.
            if now == .background { finish() }
        }
    }

    private func act(_ step: ScanStep) {
        switch step {
        case .endRoom: recording?.endRoom()
        case .nextRoom: recording?.startRoom()
        case .finish: finish()
        case .close: close(recording?.saved)
        case .discard:
            Task {
                await recording?.discard()
                close(nil)
            }
        }
    }

    private func start() async {
        guard recording == nil else { return }
        guard await AVCaptureDevice.requestAccess(for: .video) else { return problem = "scan.camera.denied" }
        guard ScanFolder.freeSpace > Recording.leastSpace else { return problem = "scan.full" }
        guard let new = try? make() else { return problem = "scan.failed" }
        recording = new
        Awake.keep("scan", true)
        new.startRoom()
    }

    private func make() throws -> Recording {
        if way == .photos { return try PhotoRecorder() }
        let settings = settings
        return try Recorder { room, number in
            switch room.sections.count == 1 ? room.sections[0].label : .unidentified {
            case .livingRoom: settings.text("room.living_room")
            case .bedroom: settings.text("room.bedroom")
            case .bathroom: settings.text("room.bathroom")
            case .kitchen: settings.text("room.kitchen")
            case .diningRoom: settings.text("room.dining_room")
            default: settings.text("room.number", ["number": "\(number)"])
            }
        }
    }

    private func finish() {
        guard let recording, recording.state.stage != .saving, recording.state.stage != .finished else { return }
        Task {
            await recording.finish()
            close(recording.saved)
        }
    }

    private func close(_ folder: ScanFolder?) {
        Awake.keep("scan", false)
        onClose(folder)
    }
}

/// What the user can choose during a scan.
enum ScanStep { case endRoom, nextRoom, finish, close, discard }

/// The camera, one hint and one large button for the next step.
struct ScanScreen<Camera: View>: View {
    let state: ScanState
    let isAlmostEmpty: () -> Bool
    let act: (ScanStep) -> Void
    @ViewBuilder let camera: Camera

    @EnvironmentObject private var settings: Settings
    @State private var asksDiscard = false
    @State private var asksEnd = false

    var body: some View {
        ZStack {
            camera.ignoresSafeArea().accessibilityHidden(true)
            VStack(spacing: 12) {
                top
                Spacer()
                bottom
            }.padding()
        }
        .animation(.default, value: state.hint)
        .onChange(of: state.hint) { _, hint in
            // Who cannot see the screen hears it.
            if let hint { UIAccessibility.post(notification: .announcement, argument: settings.text(hint.rawValue)) }
        }
        .alert(settings.text("scan.discard.ask"), isPresented: $asksDiscard) {
            Button(settings.text("scan.discard"), role: .destructive) { act(.discard) }
            Button(settings.text("scan.continue"), role: .cancel) {}
        }
        .alert(settings.text(isAlmostEmpty() ? "scan.room.few" : "scan.room.open"), isPresented: $asksEnd) {
            Button(settings.text("scan.room.end")) { act(.endRoom) }
            Button(settings.text("scan.continue"), role: .cancel) {}
        }
    }

    private var top: some View {
        HStack(alignment: .top) {
            Button { asksDiscard = true } label: {
                Image(systemName: "xmark").font(.system(size: 20, weight: .bold)).frame(width: 48, height: 48).background(.regularMaterial, in: .circle)
            }
            .accessibilityLabel(settings.text("scan.discard"))
            .disabled(state.stage == .saving || state.stage == .finished)
            Spacer()
            if state.way == .rooms || state.stage != .scanning {
                Text(settings.text("scan.photos", ["count": "\(state.photos)"]))
                    .monospacedDigit().padding(.horizontal, 16).frame(minHeight: 48).background(.regularMaterial, in: .capsule)
            } else if !state.map.views.isEmpty {
                LivePhotoMap(map: state.map)
            }
        }
    }

    @ViewBuilder private var bottom: some View {
        if let notice = state.notice { panel(settings.text(notice.rawValue)) }
        if let hint = state.hint { panel(settings.text(hint.rawValue), image: hint.image).font(.title3.bold()).transition(.opacity) }
        switch state.stage {
        case .scanning:
            if state.way == .photos { progress }
            BigButton(settings.text("scan.room.end")) {
                if isAlmostEmpty() || isOpen { asksEnd = true } else { act(.endRoom) }
            }
        case .processing:
            panel(settings.text("scan.room.processing"), busy: true)
        case .roomDone:
            panel(settings.text("scan.room.next.hint", ["count": "\(state.roomCount)"]))
            BigButton(settings.text("scan.room.next"), prominent: false) { act(.nextRoom) }
            BigButton(settings.text("scan.finish")) { act(.finish) }
        case .finished where state.hasEnded:
            BigButton(settings.text("scan.close")) { act(.close) }
        case .saving, .finished:
            panel(settings.text("scan.saving"), busy: true)
        }
    }

    /// The map says that a part of the room is missing.
    private var isOpen: Bool { !state.map.gaps.isEmpty }

    /// How far the photos of this room are.
    private var progress: some View {
        let isEnough = state.roomPhotos >= ScanState.enoughPhotos
        return VStack(alignment: .leading, spacing: 8) {
            Text(settings.text(isEnough ? isOpen ? "scan.photos.open" : "scan.photos.enough" : "scan.photos.progress",
                               ["count": "\(state.roomPhotos)", "all": "\(ScanState.enoughPhotos)"]))
            ProgressView(value: Double(min(state.roomPhotos, ScanState.enoughPhotos)), total: Double(ScanState.enoughPhotos))
                .accessibilityHidden(true)
        }
        .monospacedDigit()
        .padding().frame(maxWidth: .infinity, alignment: .leading).background(.regularMaterial, in: .rect(cornerRadius: 16))
        .accessibilityElement(children: .combine)
    }

    private func panel(_ text: String, image: String? = nil, busy: Bool = false) -> some View {
        HStack(spacing: 12) {
            if busy { ProgressView() }
            if let image { Image(systemName: image).accessibilityHidden(true) }
            Text(text).frame(maxWidth: busy ? nil : .infinity, alignment: .leading)
        }
        .padding().frame(maxWidth: .infinity).background(.regularMaterial, in: .rect(cornerRadius: 16))
        .accessibilityElement(children: .combine)
    }
}

extension Hint {
    var image: String {
        switch self {
        case .start: "iphone"
        case .walk, .sideways: "figure.walk"
        case .slower: "tortoise.fill"
        case .light: "lightbulb.fill"
        case .closer: "arrow.up.left.and.arrow.down.right"
        case .away: "arrow.down.right.and.arrow.up.left"
        case .plain: "sofa.fill"
        case .ceiling: "arrow.up"
        case .back: "arrow.uturn.backward"
        }
    }
}

struct Camera: UIViewRepresentable {
    let view: UIView
    func makeUIView(context: Context) -> UIView { view }
    func updateUIView(_ view: UIView, context: Context) {}
}

struct BigButton: View {
    let title: String
    let prominent: Bool
    let action: () -> Void

    init(_ title: String, prominent: Bool = true, action: @escaping () -> Void) {
        (self.title, self.prominent, self.action) = (title, prominent, action)
    }

    var body: some View {
        let label = Button(action: action) { Text(title).font(.headline).frame(maxWidth: .infinity, minHeight: 40) }
            .controlSize(.large).buttonBorderShape(.roundedRectangle(radius: 16))
        if prominent { label.buttonStyle(.borderedProminent) } else { label.buttonStyle(.bordered).foregroundStyle(.primary).background(.regularMaterial, in: .rect(cornerRadius: 16)) }
    }
}
