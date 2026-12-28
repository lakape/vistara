import Foundation
import Network

/// Looks for Studios with DNS service discovery. Anyone can answer: only the key of a paired Studio counts.
@MainActor
final class Finder {
    nonisolated static let port: UInt16 = 45832
    private static let most = 32

    private(set) var found: [NWEndpoint] = []
    /// The user does not let the app into the local network.
    private(set) var isDenied = false
    private var browser: NWBrowser?

    func start() {
        guard browser == nil else { return }
        let browser = NWBrowser(for: .bonjour(type: "_vistara._tcp", domain: "local."), using: .tcp)
        browser.stateUpdateHandler = { [weak self, weak browser] state in
            MainActor.assumeIsolated {
                guard let self, let browser, self.browser === browser else { return }
                switch state {
                case .waiting(.dns(DNSServiceErrorType(kDNSServiceErr_PolicyDenied))): self.isDenied = true
                case .ready: self.isDenied = false
                case .failed: self.stop()
                default: break
                }
            }
        }
        browser.browseResultsChangedHandler = { [weak self, weak browser] results, _ in
            MainActor.assumeIsolated {
                guard let self, let browser, self.browser === browser else { return }
                self.found = Array(results.map(\.endpoint).prefix(Self.most))
            }
        }
        browser.start(queue: .main)
        self.browser = browser
    }

    func stop() {
        browser?.cancel()
        (browser, found) = (nil, [])
    }

    /// Returns earlier when another Studio shows up, or when the task is cancelled.
    func wait(_ seconds: Double) async {
        let (before, end) = (found, ContinuousClock.now + .seconds(seconds))
        while ContinuousClock.now < end, found == before || found.isEmpty {
            guard (try? await Task.sleep(for: .milliseconds(100))) != nil else { return }
        }
    }

    /// From "host" or "host:port", nil if it is neither.
    nonisolated static func endpoint(_ address: String) -> NWEndpoint? {
        let parts = address.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count <= 2, !parts[0].isEmpty, !parts[0].contains(where: \.isWhitespace) else { return nil }
        guard parts.count == 2 else { return .hostPort(host: .init(String(parts[0])), port: .init(rawValue: port)!) }
        guard parts[1].allSatisfy({ ("0"..."9").contains($0) }), let port = UInt16(parts[1]), port > 0 else { return nil }
        return .hostPort(host: .init(String(parts[0])), port: .init(rawValue: port)!)
    }
}
