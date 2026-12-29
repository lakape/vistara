import Foundation

/// One connection that brings one scan to a paired Studio.
final class Session {
    private let scan: Outgoing
    private let frames: Frames
    private let progress: (Double) -> Void
    private let waits: () -> Void
    private var file: (name: String, reader: FileReader)?
    private var sent: Int64 = 0
    private var shown = ContinuousClock.now

    private init(_ scan: Outgoing, _ frames: Frames, _ waits: @escaping () -> Void, _ progress: @escaping (Double) -> Void) {
        (self.scan, self.frames, self.waits, self.progress) = (scan, frames, waits, progress)
    }

    /// Returns whether the Studio has the scan now, or why it cannot use it. Throws when the connection ends before that, and the next
    /// one goes on where this one stopped. Progress goes from 0 to 1 and starts as soon as the Studio is there. Waits is called when
    /// the Studio cannot write, and progress again when it goes on.
    static func deliver(
        _ scan: Outgoing, over socket: Socket, me: Identity, waits: @escaping () -> Void = {}, progress: @escaping (Double) -> Void
    ) async throws -> Message.ScanResult {
        let key = try me.key()
        return try await socket.use {
            let frames = try await socket.within(10) { try await Frames.connect(socket, me: key, pairs: false, knows: me.knows) }
            return try await withThrowingTaskGroup(of: Message.ScanResult.self) { group in
                // Ends the task that still reads or writes.
                defer { socket.close() }
                group.addTask { try await Session(scan, frames, waits, progress).run() }
                group.addTask {
                    try await frames.watch()
                    throw SyncError.closed
                }
                defer { group.cancelAll() }
                return try await group.next()!
            }
        }
    }

    private func run() async throws -> Message.ScanResult {
        switch try await frames.receive() {
        case .open: break
        case .unpaired: throw SyncError.unpaired(frames.remote)
        default: throw SyncError.broken
        }
        progress(0)
        try await frames.send(.scanOffer(scan.offer))
        while true {
            switch try await frames.receive() {
            case .ping: break
            case .get(let get): try await frames.send(answer(get))
            case .scanResult(let result) where result.id == scan.offer.id: return result
            case .scanWaits: waits()
            case .unpaired: throw SyncError.unpaired(frames.remote)
            default: throw SyncError.broken
            }
        }
    }

    private func answer(_ get: Message.Get) throws -> Message {
        guard (0...Message.Get.most).contains(get.count), get.from >= 0 else { throw SyncError.broken }
        guard get.scan == scan.offer.id, let before = scan.before[get.name] else { return .missing }
        do {
            if file?.name != get.name { file = (get.name, try FileReader(scan.folder.appending(path: get.name))) }
            let reader = file!.reader
            let content = try reader.read(at: get.from, count: get.count)
            sent = max(sent, before + min(get.from, reader.size) + Int64(content.count))
            if shown.duration(to: .now) > .milliseconds(100) {
                shown = .now
                progress(min(1, Double(sent) / Double(scan.total)))
            }
            return .data(from: get.from, size: reader.size, content: content)
        } catch is FileReader.Failure { return .missing }
    }
}
