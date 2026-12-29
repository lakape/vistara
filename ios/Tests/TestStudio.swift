import CryptoKit
import Foundation
import Network
@testable import Vistara

/// The other side of the handshake, which the app itself does not need.
extension Handshake {
    mutating func studioAnswers(_ first: Data) throws -> Data {
        mixHash(first)
        mixHash(Data())
        let message = ephemeral.publicKey.rawRepresentation
        mixHash(message)
        try mix(ephemeral, first)
        let key = try seal(me.publicKey.rawRepresentation)
        try mix(me, first)
        return message + key + (try seal(Data()))
    }

    /// Returns the key of the device.
    mutating func studioReads(_ last: Data) throws -> Data {
        let device = try open(last.prefix(48))
        try mix(ephemeral, device)
        _ = try open(last.suffix(16))
        return device
    }
}

/// A Studio on this machine that does what a test tells it. The real one is in core/src/Sync.
final class TestStudio: @unchecked Sendable {
    let key: Handshake.Key
    private let listener: NWListener
    private let queue = DispatchQueue(label: "studio")

    var publicKey: String { key.publicKey.rawRepresentation.hex }
    var endpoint: NWEndpoint { .hostPort(host: "127.0.0.1", port: listener.port!) }
    var address: String { "127.0.0.1:\(listener.port!.rawValue)" }

    /// Serve gets one connection after the other.
    init(key: Handshake.Key = .init(), _ serve: @escaping (TestStudio, Socket) async throws -> Void) async throws {
        self.key = key
        listener = try NWListener(using: .tcp, on: .any)
        listener.newConnectionHandler = { [weak self] connection in
            // Most tests end the connection in the middle, so an error here says nothing.
            _ = Task {
                guard let self else { return connection.cancel() }
                let socket = Socket(connection)
                defer { socket.close() }
                try await socket.open()
                try await serve(self, socket)
            }
        }
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            listener.stateUpdateHandler = { [listener] in
                switch $0 {
                case .ready: continuation.resume()
                case .failed(let error): continuation.resume(throwing: error)
                default: return
                }
                listener.stateUpdateHandler = nil
            }
            listener.start(queue: queue)
        }
    }

    deinit { listener.cancel() }

    /// Also returns the key of the device in hexadecimal.
    func shake(_ socket: Socket) async throws -> (Frames, String) {
        let frames = Frames(socket)
        let prologue = try await socket.receive(9)
        var handshake = Handshake(prologue: prologue, me: key)
        try await frames.write([handshake.studioAnswers(frames.read())])
        let device = try handshake.studioReads(try await frames.read())
        let (theirs, mine) = handshake.split()
        frames.secure((mine, theirs), hash: handshake.hash, remote: device.hex)
        return (frames, device.hex)
    }

    func refuse(_ socket: Socket, _ reason: UInt8) async throws {
        _ = try await socket.receive(9)
        try await Frames(socket).write([Data([reason])])
        // The reason has to arrive before the end does.
        try await Task.sleep(for: .milliseconds(100))
    }

    /// Asks for what is not in the folder yet, and leaves after so many pieces.
    func fetch(_ frames: Frames, into folder: URL, pieces: Int = .max, waits: Bool = false, refuses: String? = nil) async throws -> Int {
        try await frames.send(.open(.init(project: "invented", log: "log-1")))
        let bytes = try await receiveOffer(frames)
        let offer = try JSONDecoder().decode(Message.ScanOffer.self, from: bytes)
        if waits {
            try await frames.send(.scanWaits(.init(id: offer.id)))
            try await Task.sleep(for: .seconds(1))
        }
        var got = 0
        for file in offer.files {
            let url = folder.appending(path: file.name)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            var content = (try? Data(contentsOf: url)) ?? Data()
            var asked = Int64(content.count)
            var open: [Message.Get] = []
            while content.count < file.size {
                while open.count < 4, asked < file.size {
                    let get = Message.Get(scan: offer.id, name: file.name, from: asked, count: Int(min(Int64(Message.Get.most), file.size - asked)))
                    try await frames.send(.get(get))
                    open.append(get)
                    asked += Int64(get.count)
                }
                let answer = try await frames.read()
                let get = open.removeFirst()
                // The header of a frame and of the message, as in fixtures/invented/sync/messages.json.
                let head = Data([0, 16]) + withUnsafeBytes(of: get.from.bigEndian) { Data($0) } + withUnsafeBytes(of: file.size.bigEndian) { Data($0) }
                guard answer.prefix(18) == head, answer.count == 18 + get.count else { throw SyncError.broken }
                content += answer.dropFirst(18)
                try content.write(to: url)
                got += 1
                if got == pieces { return got }
            }
            guard Data(SHA256.hash(data: content)).hex == file.hash else { throw SyncError.broken }
        }
        try await frames.send(.scanResult(.init(id: offer.id, ok: refuses == nil, reason: refuses)))
        try await Task.sleep(for: .milliseconds(100))
        return got
    }

    private func receiveOffer(_ frames: Frames) async throws -> Data {
        var message = Data()
        while true {
            let frame = try await frames.read()
            message += frame.dropFirst()
            guard frame.first == 0 else { continue }
            guard message.first == 13 else { throw SyncError.broken }
            return message.dropFirst()
        }
    }

    /// Up to the code. Lies about its number if told so.
    func startPairing(_ frames: Frames, lies: Bool = false) async throws -> String {
        let number = Data((0..<32).map { _ in UInt8.random(in: 0...255) })
        try await frames.write([Pairing.commitment(frames.hash, lies ? Data(count: 32) : number)])
        let device = try await frames.read()
        try await frames.write([number])
        return Pairing.code(frames.hash, device: device, studio: number)
    }
}
