import Observation
import SwiftUI

/// Furniture from other apps on its way into the home, and what the user hears about it.
@MainActor @Observable
final class Arrivals {
    static let shared = Arrivals(.shared)

    /// What has happened since the user was told last.
    struct News: Equatable {
        var ready = 0
        var refusal: Door.Refusal?
    }

    private(set) var news: News?
    /// So many pieces wait until the home is opened.
    private(set) var ready = 0
    /// A scan needs the iPhone for itself. What comes meanwhile is only kept.
    var isHeld = false { didSet { if !isHeld, oldValue { look() } } }

    private let home: MyHome
    private let door: Door
    private var last: Task<Void, Never>?

    init(_ home: MyHome, door: Door? = nil, news: News? = nil) {
        (self.home, self.door, self.news) = (home, door ?? Door(home.folder), news)
        ready = home.folder.arrived
    }

    @discardableResult
    func take(_ file: URL) -> Task<Void, Never>? {
        guard file.isFileURL else { return nil }
        return then { [self] in
            do { try await door.keep(file, isWanted: home.isBuiltIn) } catch { await refuse(error) }
            await work()
        }
    }

    /// Takes what still waits, and counts again what the home has not taken yet.
    @discardableResult
    func look() -> Task<Void, Never> { then { [self] in await work() } }

    func heard() { news = nil }

    private func then(_ step: @escaping @MainActor () async -> Void) -> Task<Void, Never> {
        let task = Task { [last] in
            await last?.value
            await step()
        }
        last = task
        return task
    }

    private func work() async {
        while !isHeld {
            do {
                guard try await door.next() else { break }
                // An open home shows it at once.
                if !home.isOpen { news = News(ready: (news?.ready ?? 0) + 1, refusal: news?.refusal) }
            } catch { await refuse(error) }
        }
        ready = home.folder.arrived
    }

    private func refuse(_ error: Error) async {
        if home.isOpen { return await door.complain() }
        news = News(ready: news?.ready ?? 0, refusal: error as? Door.Refusal ?? .unknown)
    }
}

/// Says that furniture from another app is ready, and the one thing to do now.
struct ArrivalView: View {
    let news: Arrivals.News
    let isPaired: Bool
    let hasProject: Bool
    /// Opens the home, or pairs with the Studio first.
    let go: () -> Void
    let close: () -> Void
    @EnvironmentObject private var settings: Settings

    private var isReady: Bool { news.ready > 0 }

    var body: some View {
        ScrollView {
            VStack(spacing: 24) {
                Image(systemName: isReady ? "chair.lounge.fill" : "exclamationmark.triangle.fill").font(.system(size: 72))
                    .foregroundStyle(isReady ? AnyShapeStyle(.tint) : AnyShapeStyle(.orange)).accessibilityHidden(true)
                Text(title).font(.title.bold()).accessibilityAddTraits(.isHeader)
                if isReady { ForEach(whatToDo, id: \.self) { Text(settings.text($0)).font(.title3) } }
                if let refusal = news.refusal {
                    if isReady { Text(settings.text("home.share.refused")).font(.title3.bold()) }
                    Text(settings.text(refusal.rawValue)).font(.title3)
                }
            }
            .multilineTextAlignment(.center).padding(24).padding(.top, 24).frame(maxWidth: .infinity)
        }
        .safeAreaInset(edge: .bottom) {
            VStack(spacing: 12) {
                if isReady { BigButton(settings.text(isPaired ? "home.share.open" : "link.pair"), action: go) }
                BigButton(settings.text(isReady ? "home.share.later" : "scan.close"), prominent: !isReady, action: close)
            }
            .padding().background(.bar)
        }
    }

    private var whatToDo: [String] {
        guard isPaired else { return ["home.share.pair"] }
        let place = news.ready == 1 ? "home.share.place" : "home.share.place.many"
        return hasProject ? [place] : [place, "home.share.first"]
    }

    private var title: String {
        switch news.ready {
        case 0: settings.text("home.share.refused")
        case 1: settings.text("home.share.ready")
        default: settings.text("home.share.ready.many", ["count": "\(news.ready)"])
        }
    }
}
