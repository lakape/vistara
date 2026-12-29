import Foundation
import Network
import Observation

/// Brings scans to a paired Studio, one after the other, while the app is open. Starts again by itself after a lost connection.
@MainActor @Observable
final class StudioLink {
    enum Sending: Equatable {
        /// Another scan is on its way.
        case queued
        /// Reads the files once.
        case preparing
        /// With the progress before the connection was lost, if there was one.
        case searching(Double?)
        case sending(Double)
        /// The Studio cannot save it right now. It goes on by itself.
        case blocked(Double)
        case arrived

        case failed(Problem)
    }

    /// The raw value is the key of the text.
    enum Problem: String {
        case unpaired = "link.unpaired", refused = "link.refused", taken = "link.refused.taken", damaged = "link.refused.damaged", newer = "link.refused.newer"
        case incomplete = "link.incomplete", tooLarge = "link.too_large", key = "link.key"
        // The search goes on with these.
        case version = "link.version", network = "link.network"
    }

    private(set) var paired: [PairedStudio] = []
    /// By the name of the folder.
    private(set) var states: [String: Sending] = [:]
    /// Why the search has not found the Studio yet.
    private(set) var hint: Problem?

    private let store: IdentityStore
    private let settings: UserDefaults
    private let root: URL
    private let finder = Finder()
    private var known: Identity?
    private var queue: [String]
    private var arrived: Set<String>
    private var task: Task<Void, Never>?
    private var isOpen = false
    private var prepared: (id: String, scan: Outgoing)?

    init(store: IdentityStore = IdentityStore(), settings: UserDefaults = .standard, root: URL = ScanFolder.root) {
        (self.store, self.settings, self.root) = (store, settings, root)
        queue = (settings.stringArray(forKey: "link.waiting") ?? []).filter { FileManager.default.fileExists(atPath: root.appending(path: $0).path) }
        arrived = Set(settings.stringArray(forKey: "link.arrived") ?? [])
        paired = (try? identity())?.paired ?? []
        for id in arrived { states[id] = .arrived }
        for id in queue { states[id] = .queued }
    }

    // MARK: Studios

    func identity() throws -> Identity {
        if let known { return known }
        let loaded = try store.load()
        (known, paired) = (loaded, loaded.paired)
        return loaded
    }

    private func change(_ change: (inout Identity) -> Void) throws {
        var identity = try identity()
        change(&identity)
        try store.save(identity)
        (known, paired) = (identity, identity.paired)
    }

    func add(_ studio: PairedStudio) throws {
        try change {
            $0.paired.removeAll { $0.key == studio.key }
            $0.paired.append(studio)
        }
        restart()
    }

    func remove(_ studio: PairedStudio) throws {
        try change { $0.paired.removeAll { $0.key == studio.key } }
        restart()
    }

    // MARK: Scans

    func send(_ folder: ScanFolder) {
        guard !queue.contains(folder.id) else { return }
        arrived.remove(folder.id)
        queue.append(folder.id)
        states[folder.id] = .queued
        keep()
        if queue.count == 1 { restart() }
    }

    /// Stops sending. What the Studio has got stays there, and the next time goes on from it.
    func stop(_ folder: ScanFolder) {
        let isFirst = queue.first == folder.id
        end(folder.id, nil)
        if isFirst { restart() }
    }

    /// The scan is deleted on this iPhone.
    func forget(_ folder: ScanFolder) {
        stop(folder)
        arrived.remove(folder.id)
        states[folder.id] = nil
        keep()
    }

    private func end(_ id: String, _ state: Sending?) {
        queue.removeAll { $0 == id }
        if prepared?.id == id { prepared = nil }
        if state == .arrived { arrived.insert(id) }
        states[id] = state
        keep()
    }

    private func keep() {
        settings.set(queue, forKey: "link.waiting")
        settings.set(arrived.sorted(), forKey: "link.arrived")
    }

    // MARK: Connection

    /// The app came to the front.
    func open() {
        guard !isOpen else { return }
        isOpen = true
        restart()
    }

    /// iOS ends the connection of an app in the background anyway.
    func pause() {
        isOpen = false
        restart()
    }

    private func restart() {
        task?.cancel()
        task = nil
        finder.stop()
        hint = nil
        for id in queue {
            if let progress = progress(id) { states[id] = .searching(progress) } else if states[id] == .preparing { states[id] = .queued }
        }
        Awake.keep("studio", isOpen && !queue.isEmpty)
        guard isOpen, !queue.isEmpty else { return }
        task = Task {
            while let id = queue.first, !Task.isCancelled { await deliver(id) }
            guard !Task.isCancelled else { return }
            finder.stop()
            Awake.keep("studio", false)
        }
    }

    /// Returns when the scan has arrived or cannot, or when the task is cancelled.
    private func deliver(_ id: String) async {
        guard let me = try? identity() else { return end(id, .failed(.key)) }
        guard !me.paired.isEmpty else { return end(id, .failed(.unpaired)) }
        let scan: Outgoing
        do { scan = try await prepare(id) } catch {
            guard !Task.isCancelled else { return }
            return end(id, .failed(error as? Outgoing.Problem == .tooLarge ? .tooLarge : .incomplete))
        }
        guard !Task.isCancelled else { return }
        finder.start()
        var wait = 0.25
        while true {
            search: for await (_, socket) in Socket.open(targets(me)) {
                do {
                    let result = try await Session.deliver(scan, over: socket, me: me, waits: {
                        Task { @MainActor in self.block(id) }
                    }, progress: { progress in
                        Task { @MainActor in self.show(id, progress) }
                    })
                    guard !Task.isCancelled else { return }
                    return end(id, result.ok ? .arrived : .failed(Self.problem(result.reason)))
                } catch {
                    guard !Task.isCancelled else { return }
                    switch error {
                    case SyncError.unpaired(let key):
                        // Without the key it is a stranger, so a paired one is tried next.
                        do { try change { $0.paired.removeAll { $0.key == key } } } catch { return end(id, .failed(.key)) }
                        // The next round has the changed list.
                        return
                    case SyncError.refused(.version): hint = .version
                    default: break
                    }
                    if let progress = progress(id) {
                        states[id] = .searching(progress)
                        wait = 0.25
                        // It was there a moment ago, so do not wait for those that never answered.
                        break search
                    }
                }
            }
            guard !Task.isCancelled else { return }
            if finder.isDenied { hint = .network } else if hint == .network { hint = nil }
            await finder.wait(wait)
            guard !Task.isCancelled else { return }
            wait = min(wait * 2, 5)
            finder.start()
        }
    }

    private func targets(_ me: Identity) -> [NWEndpoint] {
        let typed = me.paired.compactMap(\.address).compactMap(Finder.endpoint)
        var seen = Set<NWEndpoint>()
        return (finder.found + typed).filter { seen.insert($0).inserted }
    }

    private static func problem(_ reason: String?) -> Problem {
        switch reason.flatMap(Message.ScanResult.Reason.init) {
        case .taken: .taken
        case .damaged: .damaged
        case .newer: .newer
        case .unfit, nil: .refused
        }
    }

    /// While a Studio is there.
    private func progress(_ id: String) -> Double? {
        switch states[id] {
        case .sending(let progress), .blocked(let progress): progress
        default: nil
        }
    }

    private func block(_ id: String) {
        if let progress = progress(id) { states[id] = .blocked(progress) }
    }

    private func show(_ id: String, _ progress: Double) {
        switch states[id] {
        case .searching(let before): states[id] = .sending(max(progress, before ?? 0))
        case .sending(let before), .blocked(let before): states[id] = .sending(max(progress, before))
        default: return
        }
        hint = nil
    }

    private func prepare(_ id: String) async throws -> Outgoing {
        if case .searching = states[id] {} else { states[id] = .preparing }
        if prepared?.id != id {
            let folder = ScanFolder(url: root.appending(path: id))
            let work = Task.detached(priority: .userInitiated) { try Outgoing(folder) }
            let scan = try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
            prepared = (id, scan)
        }
        if states[id] == .preparing { states[id] = .searching(nil) }
        return prepared!.scan
    }
}
