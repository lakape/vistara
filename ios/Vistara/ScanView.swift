import AVFoundation
import RoomPlan
import SwiftUI

/// The camera with one large button for the next step.
struct ScanView: View {
    let onClose: (ScanFolder?) -> Void

    @EnvironmentObject private var settings: Settings
    @Environment(\.scenePhase) private var phase
    @State private var recorder: Recorder?
    @State private var problem: String?
    @State private var askDiscard = false

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            if let recorder {
                Camera(view: recorder.view).ignoresSafeArea().accessibilityHidden(true)
                VStack(spacing: 12) {
                    top(recorder)
                    Spacer()
                    bottom(recorder)
                }.padding()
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
        .alert(settings.text("scan.discard.ask"), isPresented: $askDiscard) {
            Button(settings.text("scan.discard"), role: .destructive) {
                Task {
                    await recorder?.discard()
                    close(nil)
                }
            }
            Button(settings.text("scan.continue"), role: .cancel) {}
        }
    }

    private func top(_ recorder: Recorder) -> some View {
        HStack(alignment: .top) {
            Button { askDiscard = true } label: {
                Image(systemName: "xmark").font(.title3.bold()).frame(width: 48, height: 48).background(.regularMaterial, in: .circle)
            }
            .accessibilityLabel(settings.text("scan.discard"))
            .disabled(recorder.stage == .saving || recorder.stage == .finished)
            Spacer()
            Text(settings.text("scan.photos", ["count": "\(recorder.photos)"]))
                .monospacedDigit().padding(.horizontal, 16).frame(minHeight: 48).background(.regularMaterial, in: .capsule)
        }
    }

    @ViewBuilder private func bottom(_ recorder: Recorder) -> some View {
        if let notice = recorder.notice { hint(settings.text(notice.rawValue)) }
        switch recorder.stage {
        case .scanning:
            BigButton(settings.text("scan.room.end")) { recorder.endRoom() }
        case .processing:
            hint(settings.text("scan.room.processing"), busy: true)
        case .roomDone:
            hint(settings.text("scan.room.next.hint", ["count": "\(recorder.roomCount)"]))
            BigButton(settings.text("scan.room.next"), prominent: false) { recorder.startRoom() }
            BigButton(settings.text("scan.finish")) { finish() }
        case .finished where recorder.hasEnded:
            BigButton(settings.text("scan.close")) { close(recorder.saved) }
        case .saving, .finished:
            hint(settings.text("scan.saving"), busy: true)
        }
    }

    private func hint(_ text: String, busy: Bool = false) -> some View {
        HStack(spacing: 12) {
            if busy { ProgressView() }
            Text(text)
        }
        .padding().frame(maxWidth: .infinity).background(.regularMaterial, in: .rect(cornerRadius: 16))
        .accessibilityElement(children: .combine)
    }

    private func start() async {
        guard recorder == nil else { return }
        guard await AVCaptureDevice.requestAccess(for: .video) else { return problem = "scan.camera.denied" }
        guard ScanFolder.freeSpace > Recorder.leastSpace else { return problem = "scan.full" }
        let settings = settings
        guard let new = try? Recorder(roomName: { room, number in
            switch room.sections.count == 1 ? room.sections[0].label : .unidentified {
            case .livingRoom: settings.text("room.living_room")
            case .bedroom: settings.text("room.bedroom")
            case .bathroom: settings.text("room.bathroom")
            case .kitchen: settings.text("room.kitchen")
            case .diningRoom: settings.text("room.dining_room")
            default: settings.text("room.number", ["number": "\(number)"])
            }
        }) else { return problem = "scan.failed" }
        recorder = new
        UIApplication.shared.isIdleTimerDisabled = true
        new.startRoom()
    }

    private func finish() {
        guard let recorder, recorder.stage != .saving, recorder.stage != .finished else { return }
        Task {
            await recorder.finish()
            close(recorder.saved)
        }
    }

    private func close(_ folder: ScanFolder?) {
        UIApplication.shared.isIdleTimerDisabled = false
        onClose(folder)
    }
}

private struct Camera: UIViewRepresentable {
    let view: RoomCaptureView
    func makeUIView(context: Context) -> RoomCaptureView { view }
    func updateUIView(_ view: RoomCaptureView, context: Context) {}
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
        if prominent { label.buttonStyle(.borderedProminent) } else { label.buttonStyle(.bordered).background(.regularMaterial, in: .rect(cornerRadius: 16)) }
    }
}
