import SwiftUI

/// Sends one scan and shows how far it is.
struct SendBar: View {
    let folder: ScanFolder
    @EnvironmentObject private var settings: Settings
    @Environment(StudioLink.self) private var link
    @State private var isPairing = false

    private var state: StudioLink.Sending? { link.states[folder.id] }

    var body: some View {
        VStack(spacing: 12) {
            if let state {
                SendingLabel(state: state).frame(maxWidth: .infinity, alignment: .leading)
                if case .searching = state, let hint = link.hint {
                    ProblemText(key: hint.rawValue, needsNetwork: hint == .network)
                }
            }
            if state == nil {
                Text(settings.text("link.send.hint")).font(.subheadline).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
            }
            switch state {
            case nil: BigButton(settings.text("link.send")) { send() }
            case .arrived: BigButton(settings.text("link.send.again"), prominent: false) { send() }
            case .failed(.unpaired): BigButton(settings.text("link.pair")) { send() }
            case .failed: BigButton(settings.text("link.send.again")) { send() }
            default: BigButton(settings.text("link.stop"), prominent: false) { link.stop(folder) }
            }
        }
        .padding()
        .background(.bar)
        .sheet(isPresented: $isPairing) { PairView(link) { link.send(folder) } }
    }

    private func send() {
        if link.paired.isEmpty { isPairing = true } else { link.send(folder) }
    }
}

/// Where a scan is on its way to the Studio.
struct SendingLabel: View {
    let state: StudioLink.Sending
    @EnvironmentObject private var settings: Settings

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            IconText(text: text, image: image, color: color)
            if let progress { ProgressView(value: progress) }
        }
        .monospacedDigit()
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(text)
    }

    private var progress: Double? {
        switch state {
        case .sending(let progress), .blocked(let progress): progress
        case .searching(let progress): progress
        default: nil
        }
    }

    private var text: String {
        func percent(_ progress: Double) -> [String: String] {
            // Only a scan that has arrived is at 100.
            ["percent": min(0.99, progress).formatted(.percent.precision(.fractionLength(0)).rounded(rule: .down).locale(settings.locale))]
        }
        switch state {
        case .queued: return settings.text("link.queued")
        case .preparing: return settings.text("link.preparing")
        case .searching(nil): return settings.text("link.searching")
        case .searching(let progress?): return settings.text("link.lost", percent(progress))
        case .sending(let progress): return settings.text("link.sending", percent(progress))
        case .blocked: return settings.text("link.blocked")
        case .arrived: return settings.text("link.arrived")
        case .failed(let problem): return settings.text(problem.rawValue)
        }
    }

    private var image: String {
        switch state {
        case .queued, .preparing: "clock"
        case .blocked: "externaldrive.badge.exclamationmark"
        case .searching: "magnifyingglass"
        case .sending: "arrow.up"
        case .arrived: "checkmark.circle.fill"
        case .failed: "exclamationmark.triangle"
        }
    }

    private var color: Color {
        switch state {
        case .arrived: .green
        case .failed: .red
        default: .secondary
        }
    }
}

/// Only the icon has a colour, so the text stays easy to read.
private struct IconText: View {
    let text: String
    let image: String
    let color: Color

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Image(systemName: image).foregroundStyle(color).accessibilityHidden(true)
            Text(text)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(text)
    }
}

private struct ProblemText: View {
    let key: String
    var needsNetwork = false
    @EnvironmentObject private var settings: Settings

    var body: some View {
        VStack(spacing: 12) {
            IconText(text: settings.text(key), image: "exclamationmark.triangle", color: .red).frame(maxWidth: .infinity, alignment: .leading)
            if needsNetwork {
                BigButton(settings.text("scan.camera.open"), prominent: false) {
                    UIApplication.shared.open(URL(string: UIApplication.openSettingsURLString)!)
                }
            }
        }
    }
}

/// Finds a Studio, shows the code, and asks whether it is the same on both.
struct PairView: View {
    private let onPaired: () -> Void
    @State private var pairing: Pairing
    @State private var address = ""
    @EnvironmentObject private var settings: Settings
    @Environment(\.dismiss) private var dismiss
    @ScaledMetric(relativeTo: .largeTitle) private var digits = 56

    init(_ link: StudioLink, onPaired: @escaping () -> Void = {}) {
        self.onPaired = onPaired
        _pairing = State(initialValue: Pairing(link))
    }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 24) { content }.padding()
            }
            .navigationTitle(settings.text("link.pair"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                if pairing.state != .paired { Button(settings.text("scan.close")) { dismiss() } }
            }
        }
        .onAppear { pairing.search() }
        .onDisappear { pairing.cancel() }
        .onChange(of: pairing.state) { _, now in
            if now == .paired { onPaired() }
        }
    }

    @ViewBuilder private var content: some View {
        switch pairing.state {
        case .searching:
            busy("link.searching")
            Text(settings.text("link.pairing.hint")).frame(maxWidth: .infinity, alignment: .leading)
            if let hint = pairing.hint { ProblemText(key: hint.rawValue, needsNetwork: hint == .network) }
            Divider()
            typed
        case .connecting:
            busy("link.searching")
        case .comparing(let code):
            show(code)
            Text(settings.text("link.pairing.compare")).font(.title3).multilineTextAlignment(.center)
            BigButton(settings.text("link.pairing.yes")) { pairing.answer(true) }
            BigButton(settings.text("link.pairing.no"), prominent: false) { pairing.answer(false) }
        case .waiting(let code):
            show(code)
            busy("link.pairing.confirm")
        case .paired:
            Image(systemName: "checkmark.circle.fill").font(.system(size: digits)).foregroundStyle(.green).accessibilityHidden(true)
            Text(settings.text("link.pairing.paired")).font(.title3)
            BigButton(settings.text("settings.done")) { dismiss() }
        case .failed(let problem):
            ProblemText(key: problem.rawValue)
            BigButton(settings.text("link.pairing.retry")) { pairing.search() }
            Divider()
            typed
        }
    }

    private func busy(_ key: String) -> some View {
        HStack(spacing: 12) {
            ProgressView()
            Text(settings.text(key))
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    private func show(_ code: String) -> some View {
        Text(code).font(.system(size: digits, weight: .bold, design: .monospaced)).lineLimit(1).minimumScaleFactor(0.4)
            .speechSpellsOutCharacters()
    }

    @ViewBuilder private var typed: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(settings.text("link.address.hint"))
            TextField(settings.text("link.address"), text: $address)
                .textFieldStyle(.roundedBorder).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
                .onSubmit { pairing.connect(to: address) }
            BigButton(settings.text("link.address.connect"), prominent: false) { pairing.connect(to: address) }
                .disabled(address.isEmpty)
        }
    }
}

/// A Studio in the settings. It has no name, so it shows the day.
struct PairedRow: View {
    let studio: PairedStudio
    @EnvironmentObject private var settings: Settings
    @Environment(StudioLink.self) private var link
    @State private var asks = false

    var body: some View {
        HStack {
            Text(settings.text("link.since", ["day": studio.since.formatted(.dateTime.day().month().year().locale(settings.locale))]))
            Spacer()
            Button(settings.text("link.remove"), role: .destructive) { asks = true }.buttonStyle(.borderless)
        }
        .alert(settings.text("link.remove.ask"), isPresented: $asks) {
            Button(settings.text("link.remove"), role: .destructive) { try? link.remove(studio) }
            Button(settings.text("scan.keep"), role: .cancel) {}
        }
    }
}
