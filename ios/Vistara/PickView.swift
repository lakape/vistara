import PhotosUI
import SwiftUI

/// Makes a scan of photos that are already on the iPhone.
struct PickView: View {
    let onDone: (ScanFolder) -> Void

    static let most = 300
    /// With fewer photos the user hears that more work better.
    static let few = 20

    @Environment(\.dismiss) private var dismiss
    @State private var stage = PickScreen.Stage.choosing
    @State private var isPicking = false
    @State private var items: [PhotosPickerItem] = []
    @State private var work: Task<Void, Never>?

    var body: some View {
        PickScreen(stage: stage, choose: { isPicking = true }, use: read, close: { dismiss() })
            // The iPhone shows the photos itself and gives the app only the chosen ones, so it needs no permission.
            .photosPicker(isPresented: $isPicking, selection: $items, maxSelectionCount: Self.most, matching: .images, preferredItemEncoding: .current)
            .onChange(of: items) { _, items in
                guard !items.isEmpty else { return }
                if items.count < Self.few { stage = .few(items.count) } else { read() }
            }
            .interactiveDismissDisabled(work != nil)
            .onDisappear {
                work?.cancel()
                Awake.keep("pick", false)
            }
    }

    private func read() {
        guard ScanFolder.freeSpace > Recording.leastSpace else { return stage = .failed("scan.full") }
        let items = items
        stage = .reading(0, items.count)
        Awake.keep("pick", true)
        work = Task {
            defer {
                Awake.keep("pick", false)
                work = nil
                self.items = []
            }
            do {
                let folder = try await ScanFolder.gather(items.count, read: { stage = .reading($0, items.count) },
                                                         load: { try? await items[$0].loadTransferable(type: Data.self) })
                if let folder { onDone(folder) } else { stage = .failed("phone.photos.unknown") }
            } catch is CancellationError {
            } catch { stage = .failed("pick.failed") }
        }
    }
}

struct PickScreen: View {
    enum Stage: Equatable {
        case choosing
        case few(Int)
        /// So many of all.
        case reading(Int, Int)
        /// The key of the text.
        case failed(String)
    }

    let stage: Stage
    let choose: () -> Void
    let use: () -> Void
    let close: () -> Void
    @EnvironmentObject private var settings: Settings

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 24) {
                    Image(systemName: "photo.on.rectangle.angled").font(.system(size: 88)).foregroundStyle(.tint).accessibilityHidden(true)
                    content
                }
                .padding(24).frame(maxWidth: .infinity)
            }
            .safeAreaInset(edge: .bottom) { VStack(spacing: 12) { buttons }.padding() }
            .navigationTitle(settings.text("pick.title"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { Button(settings.text("scan.close"), action: close) }
        }
    }

    @ViewBuilder private var content: some View {
        switch stage {
        case .choosing: text(settings.text("pick.hint"))
        case .few(let count): text(settings.text("pick.few", ["count": "\(count)"]))
        case .reading(let done, let all):
            VStack(spacing: 12) {
                text(settings.text("pick.reading", ["count": "\(done)", "all": "\(all)"])).monospacedDigit()
                ProgressView(value: Double(done), total: Double(max(all, 1))).accessibilityHidden(true)
            }
        case .failed(let key): text(settings.text(key))
        }
    }

    @ViewBuilder private var buttons: some View {
        switch stage {
        case .choosing, .failed: BigButton(settings.text("phone.photos.choose"), action: choose)
        case .few:
            BigButton(settings.text("pick.use"), action: use)
            BigButton(settings.text("pick.again"), prominent: false, action: choose)
        case .reading: EmptyView()
        }
    }

    private func text(_ text: String) -> some View { Text(text).font(.title3).multilineTextAlignment(.center) }
}
