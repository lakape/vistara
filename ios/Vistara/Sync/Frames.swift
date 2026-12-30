import CryptoKit
import Foundation
import Network
import os

/// A TCP connection.
final class Socket: @unchecked Sendable {
    private let connection: NWConnection
    /// Only used on the queue of the connection.
    private var opening: CheckedContinuation<Void, Error>?
    private let isClosed = OSAllocatedUnfairLock(initialState: false)

    init(_ connection: NWConnection) { self.connection = connection }

    convenience init(to endpoint: NWEndpoint) {
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let parameters = NWParameters(tls: nil, tcp: tcp)
        // The Studio only listens on IPv4.
        (parameters.defaultProtocolStack.internetProtocol as? NWProtocolIP.Options)?.version = .v4
        self.init(NWConnection(to: endpoint, using: parameters))
    }

    deinit { connection.cancel() }

    /// Those that answer, in the order they do. A Studio that is gone may still be announced, and nobody has to wait for it.
    static func open(_ endpoints: [NWEndpoint]) -> AsyncStream<(NWEndpoint, Socket)> {
        AsyncStream { answers in
            Task {
                await withTaskGroup(of: Void.self) { group in
                    for endpoint in endpoints {
                        group.addTask {
                            let socket = Socket(to: endpoint)
                            if (try? await socket.open()) != nil { answers.yield((endpoint, socket)) }
                        }
                    }
                }
                answers.finish()
            }
        }
    }

    /// Closes the connection at the end, also when the task is cancelled.
    func use<T>(_ work: () async throws -> T) async throws -> T {
        defer { close() }
        return try await withTaskCancellationHandler { try await work() } onCancel: { close() }
    }

    /// Closes the connection if the work takes longer.
    func within<T>(_ seconds: Double, _ work: () async throws -> T) async throws -> T {
        let timer = Task {
            try await Task.sleep(for: .seconds(seconds))
            close()
        }
        defer { timer.cancel() }
        return try await work()
    }

    func open() async throws { try await within(5) { try await start() } }

    private func start() async throws {
        try await withCheckedThrowingContinuation { continuation in
            let queue = DispatchQueue(label: "app.vistara.socket")
            queue.async { [self] in
                opening = continuation
                connection.stateUpdateHandler = { [weak self] in self?.changed($0) }
                connection.start(queue: queue)
                // Closed before it was open.
                if isClosed.withLock({ $0 }) { opened(.failure(SyncError.closed)) }
            }
        }
    }

    private func changed(_ state: NWConnection.State) {
        switch state {
        case .ready: opened(.success(()))
        case .failed, .cancelled: opened(.failure(SyncError.closed))
        // iOS is still asking the user about the local network.
        case .waiting where connection.currentPath?.unsatisfiedReason == .localNetworkDenied: break
        case .waiting: opened(.failure(SyncError.closed))
        default: break
        }
    }

    private func opened(_ result: Result<Void, Error>) {
        opening?.resume(with: result)
        opening = nil
    }

    /// "host:port" of the other side while it is connected.
    var address: String? {
        guard case .hostPort(.ipv4(let host), let port)? = connection.currentPath?.remoteEndpoint else { return nil }
        return host.rawValue.map(String.init).joined(separator: ".") + ":\(port.rawValue)"
    }

    func receive(_ count: Int) async throws -> Data {
        try await withCheckedThrowingContinuation { continuation in
            connection.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, _ in
                if let data, data.count == count { continuation.resume(returning: data) } else { continuation.resume(throwing: SyncError.closed) }
            }
        }
    }

    /// In the order of the calls. Done is called when there is room for more.
    func send(_ data: Data, done: @escaping (Error?) -> Void) {
        connection.send(content: data, completion: .contentProcessed { done($0 == nil ? nil : SyncError.closed) })
    }

    func close() {
        isClosed.withLock { $0 = true }
        connection.cancel()
    }
}

/// 2 bytes of length, big endian, then the content. After the handshake the content is encrypted.
final class Frames: @unchecked Sendable {
    static let mostPlain = Int(UInt16.max) - Cipher.tag

    let socket: Socket
    private(set) var hash = Data()
    /// The key of the Studio in hexadecimal.
    private(set) var remote = ""
    private var receiving: Cipher?

    /// 2 tasks write, and the counter of the cipher has to match the order on the wire.
    private let gate = NSLock()
    private var sending: Cipher?
    private var unsent = 0
    private var lastSent = ContinuousClock.now
    private var lastReceived = ContinuousClock.now

    init(_ socket: Socket) { self.socket = socket }

    static func prologue(pairs: Bool) -> Data { Data("vistara\u{2}\(pairs ? "p" : "s")".utf8) }

    /// Knows is asked before this iPhone has said who it is.
    static func connect(_ socket: Socket, me: Handshake.Key, pairs: Bool, knows: (String) -> Bool) async throws -> Frames {
        let frames = Frames(socket)
        let prologue = prologue(pairs: pairs)
        var handshake = Handshake(prologue: prologue, me: me)
        let first = try handshake.first()
        try await frames.write([first], before: prologue)
        let answer = try await frames.read()
        if answer.count == 1 { throw Refusal(rawValue: answer.first!).map(SyncError.refused) ?? .broken }
        let (studio, reply) = try handshake.answer(answer)
        guard pairs || knows(studio.hex) else { throw SyncError.stranger }
        try await frames.write([reply])
        frames.secure(handshake.split(), hash: handshake.hash, remote: studio.hex)
        return frames
    }

    func secure(_ ciphers: (Cipher, Cipher), hash: Data = Data(), remote: String = "") {
        (sending, receiving, self.hash, self.remote) = (ciphers.0, ciphers.1, hash, remote)
    }

    /// The contents go out together, with nothing of another task in between.
    func write(_ contents: [Data], before: Data = Data()) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            gate.withLock {
                do {
                    var bytes = before
                    for content in contents {
                        let text = try sending?.seal(content) ?? content
                        bytes.append(contentsOf: [UInt8(text.count >> 8), UInt8(text.count & 0xFF)])
                        bytes.append(text)
                    }
                    if unsent == 0 { lastSent = .now }
                    unsent += 1
                    socket.send(bytes) { [self] error in
                        gate.withLock {
                            unsent -= 1
                            lastSent = .now
                        }
                        if let error { continuation.resume(throwing: error) } else { continuation.resume() }
                    }
                } catch { continuation.resume(throwing: error) }
            }
        }
    }

    func read() async throws -> Data {
        let length = try await socket.receive(2)
        let count = Int(length[length.startIndex]) << 8 | Int(length[length.startIndex + 1])
        guard count > (receiving == nil ? 0 : Cipher.tag) else { throw SyncError.broken }
        let text = try await socket.receive(count)
        gate.withLock { lastReceived = .now }
        return try receiving?.open(text) ?? text
    }

    // MARK: Messages

    /// A frame starts with this byte.
    private static let last: UInt8 = 0, more: UInt8 = 1
    /// A device that does not join is never sent a project, so everything it gets is short.
    private static let mostReceived = 1 << 20

    static func contents(of message: Data) -> [Data] {
        stride(from: 0, to: message.count, by: mostPlain - 1).map { at in
            let part = message.dropFirst(at).prefix(mostPlain - 1)
            return Data([at + part.count < message.count ? more : last]) + part
        }
    }

    func send(_ message: Message) async throws { try await write(Self.contents(of: message.encoded())) }

    func receive() async throws -> Message {
        var message = Data()
        while true {
            let frame = try await read()
            guard frame.count > 1, frame.first! <= Self.more, message.count + frame.count <= Self.mostReceived else { throw SyncError.broken }
            message.append(frame.dropFirst())
            if frame.first == Self.last { return try Message(message) }
        }
    }

    /// Says every now and then that this iPhone is still there, and ends when the Studio is not.
    func watch() async throws {
        while true {
            try await Task.sleep(for: .milliseconds(500))
            let (sent, isSending, received) = gate.withLock { (lastSent, unsent > 0, lastReceived) }
            if received.duration(to: .now) > .seconds(10) || (isSending && sent.duration(to: .now) > .seconds(10)) { throw SyncError.closed }
            if !isSending && sent.duration(to: .now) > .seconds(3) { try await send(.ping) }
        }
    }
}
