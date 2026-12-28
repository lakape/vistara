import CryptoKit
import Foundation
import Network
import Observation

/// Both devices show the same 6 digits, and the user says on both that they match.
/// The Studio commits to its number before it sees the one of this iPhone, so someone in the middle has a single guess.
@MainActor @Observable
final class Pairing {
    enum State: Equatable {
        case searching
        case connecting
        case comparing(String)
        /// Waits for the answer on the Studio.
        case waiting(String)
        case paired
        case failed(Problem)
    }

    /// The raw value is the key of the text.
    enum Problem: String {
        case closed = "link.pairing.closed", busy = "link.pairing.busy", version = "link.version", network = "link.network"
        case noAnswer = "link.no_answer", address = "link.address.wrong"
        case different = "link.pairing.different", ended = "link.pairing.ended", key = "link.key"
    }

    private(set) var state = State.searching
    /// Why there is no code yet. The search goes on.
    private(set) var hint: Problem?

    private let link: StudioLink
    private let finder = Finder()
    private var task: Task<Void, Never>?
    private var answers: AsyncStream<Bool>.Continuation?
    /// Where the codes differed. Only tried again if there is no other.
    private var doubted: Set<NWEndpoint> = []

    init(_ link: StudioLink) { self.link = link }

    /// Asks every Studio that is found until one is open for pairing.
    func search() {
        restart(.searching) { [self] in
            finder.start()
            while !Task.isCancelled {
                let endpoints = finder.found.contains { !doubted.contains($0) } ? finder.found.filter { !doubted.contains($0) } : finder.found
                for await (endpoint, socket) in Socket.open(endpoints) {
                    do { return try await pair(endpoint, socket) } catch {
                        guard !Task.isCancelled, state == .searching else { throw error }
                        // One that is not ready must not hide the hint of one that says why.
                        hint = Self.problem(of: error) ?? hint
                    }
                }
                if finder.isDenied { hint = .network } else if hint == .network || finder.found.isEmpty { hint = nil }
                await finder.wait(2)
                // The search ends on its own if the browser does.
                finder.start()
            }
        }
    }

    func connect(to address: String) {
        guard let endpoint = Finder.endpoint(address) else { return fail(.address) }
        restart(.connecting) { [self] in
            do {
                let socket = Socket(to: endpoint)
                try await socket.open()
                try await pair(endpoint, socket, address: address)
            } catch {
                guard state == .connecting else { throw error }
                fail(Self.problem(of: error) ?? .noAnswer)
            }
        }
    }

    /// The user has compared the codes.
    func answer(_ same: Bool) {
        guard case .comparing(let code) = state else { return }
        state = same ? .waiting(code) : .failed(.different)
        answers?.yield(same)
    }

    func cancel() {
        task?.cancel()
        finder.stop()
    }

    private func fail(_ problem: Problem) {
        cancel()
        state = .failed(problem)
    }

    private func restart(_ state: State, _ run: @escaping @MainActor () async throws -> Void) {
        cancel()
        (self.state, hint) = (state, nil)
        task = Task { [self] in
            do { try await run() } catch {
                // Whoever cancelled has said already what is next.
                guard !Task.isCancelled else { return }
                if state == .failed(.different) { return finder.stop() }
                fail(error is IdentityStore.Unavailable ? .key : .ended)
            }
        }
    }

    private static func problem(of error: Error) -> Problem? {
        switch error {
        case SyncError.refused(.pairingClosed): .closed
        case SyncError.refused(.busy): .busy
        case SyncError.refused(.version): .version
        case is IdentityStore.Unavailable: .key
        default: nil
        }
    }

    private func pair(_ endpoint: NWEndpoint, _ socket: Socket, address: String? = nil) async throws {
        let me = try link.identity().key()
        try await socket.use {
            let (frames, code) = try await socket.within(10) { try await Self.code(socket, me) }
            let (stream, answers) = AsyncStream.makeStream(of: Bool.self)
            self.answers = answers
            try Task.checkCancellation()
            state = .comparing(code)
            let same = try await socket.within(120) {
                try await withThrowingTaskGroup(of: Bool.self) { group in
                    defer {
                        group.cancelAll()
                        // Ends the task that still reads.
                        socket.close()
                    }
                    // Kind 0: only a Studio pairs with an iPhone.
                    group.addTask { try await frames.read() == Data([1, 0]) }
                    group.addTask {
                        guard let same = await stream.first(where: { _ in true }) else { throw CancellationError() }
                        try await frames.write([same ? Data([1, 2]) : Data([0])])
                        return same
                    }
                    for try await yes in group where !yes { return false }
                    return true
                }
            }
            guard same else {
                if state == .failed(.different) { doubted.insert(endpoint) }
                throw SyncError.closed
            }
            try link.add(PairedStudio(key: frames.remote, since: .now, address: address))
            state = .paired
            finder.stop()
        }
    }

    /// The part until both show the code.
    private nonisolated static func code(_ socket: Socket, _ me: Handshake.Key) async throws -> (Frames, String) {
        let frames = try await Frames.connect(socket, me: me, pairs: true, knows: { _ in true })
        let device = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) }
        return (frames, try await exchange(frames, device))
    }

    nonisolated static func exchange(_ frames: Frames, _ device: Data) async throws -> String {
        let promised = try await frames.read()
        try await frames.write([device])
        let studio = try await frames.read()
        guard studio.count == 32, commitment(frames.hash, studio) == promised else { throw SyncError.broken }
        return code(frames.hash, device: device, studio: studio)
    }

    nonisolated static func commitment(_ hash: Data, _ studio: Data) -> Data {
        Data(SHA256.hash(data: Data("vistara pairing commitment".utf8) + hash + studio))
    }

    nonisolated static func code(_ hash: Data, device: Data, studio: Data) -> String {
        let digest = SHA256.hash(data: Data("vistara pairing code".utf8) + hash + device + studio)
        return String(format: "%06llu", digest.prefix(8).reduce(UInt64(0)) { $0 << 8 | UInt64($1) } % 1_000_000)
    }
}
