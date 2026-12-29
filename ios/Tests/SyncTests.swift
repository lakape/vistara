import CryptoKit
import Network
import XCTest
@testable import Vistara

final class SyncTests: XCTestCase {
    private var root: URL!
    private var store: IdentityStore!
    private var settings: UserDefaults!

    override func setUpWithError() throws {
        root = URL.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        store = IdentityStore(service: "test-\(UUID().uuidString)")
        settings = UserDefaults(suiteName: "test")
        settings.removePersistentDomain(forName: "test")
    }

    override func tearDownWithError() throws {
        try FileManager.default.removeItem(at: root)
        store.delete()
        settings.removePersistentDomain(forName: "test")
    }

    // MARK: Vectors

    private struct Vector: Decodable {
        struct Side: Decodable { var secret, `public`, ephemeral: String }
        struct Frame: Decodable { var from, plain, frame: String }
        var prologue: String
        var device, studio: Side
        var handshake: [String]
        var hash: String
        var studioNumber, deviceNumber, commitment, code: String?
        var frames: [Frame]
    }

    private func vector<T: Decodable>(_ name: String) throws -> T {
        let url = try XCTUnwrap(Bundle(for: Self.self).url(forResource: "sync", withExtension: nil))
        return try JSONDecoder().decode(T.self, from: Data(contentsOf: url.appending(path: name)))
    }

    private func handshake(_ side: Vector.Side, _ prologue: Data) throws -> Handshake {
        Handshake(prologue: prologue, me: try .init(rawRepresentation: Data(hex: side.secret)), ephemeral: try .init(rawRepresentation: Data(hex: side.ephemeral)))
    }

    func testHandshakesAndFramesMatchTheVectors() throws {
        for (name, pairs) in [("pairing.json", true), ("session.json", false)] {
            let vector: Vector = try vector(name)
            XCTAssertEqual(Frames.prologue(pairs: pairs).hex, vector.prologue)
            var device = try handshake(vector.device, Data(hex: vector.prologue))
            var studio = try handshake(vector.studio, Data(hex: vector.prologue))
            let first = try device.first()
            let second = try studio.studioAnswers(first)
            let (key, third) = try device.answer(second)
            XCTAssertEqual([first.hex, second.hex, third.hex], vector.handshake)
            XCTAssertEqual(key.hex, vector.studio.public)
            XCTAssertEqual(try studio.studioReads(third).hex, vector.device.public)
            XCTAssertEqual(device.hash.hex, vector.hash)
            XCTAssertEqual(studio.hash.hex, vector.hash)

            var (sending, receiving) = device.split()
            for frame in vector.frames {
                let (plain, sent) = (Data(hex: frame.plain), Data(hex: frame.frame))
                XCTAssertEqual(Data([UInt8(0), UInt8(sent.count - 2)]), sent.prefix(2))
                if frame.from == "device" { XCTAssertEqual(try sending.seal(plain), sent.dropFirst(2)) } else {
                    XCTAssertEqual(try receiving.open(sent.dropFirst(2)), plain)
                }
            }
            guard pairs else { continue }
            let (mine, theirs) = (Data(hex: vector.deviceNumber!), Data(hex: vector.studioNumber!))
            XCTAssertEqual(Pairing.commitment(device.hash, theirs).hex, vector.commitment)
            XCTAssertEqual(Pairing.code(device.hash, device: mine, studio: theirs), vector.code)
        }
    }

    func testMessagesMatchTheVectors() throws {
        struct Example: Decodable { var kind: UInt8, name, from, content: String }
        let examples: [Example] = try vector("messages.json")
        XCTAssertEqual(examples.map(\.kind), Array(1...19))
        let file = Message.ScanOffer.File(name: "scan.json", size: 5, hash: "a0d5b1d283deb3666314daff4bcc72968cbb13cf3f23434b633f936f78977879")
        let known: [UInt8: Message] = [
            1: .open(.init(project: "invented", log: "log-1")), 12: .ping, 13: .scanOffer(.init(id: "flat", files: [file])),
            14: .scanResult(.init(id: "flat", ok: true)), 15: .get(.init(scan: "flat", name: "scan.json", from: 0, count: 61440)),
            16: .data(from: 0, size: 5, content: Data("scan\n".utf8)), 17: .missing, 18: .unpaired, 19: .scanWaits(.init(id: "flat")),
        ]
        for example in examples {
            let content = example.kind == 16 ? Data(hex: example.content) : Data(example.content.utf8)
            let bytes = Data([example.kind]) + content
            guard let message = known[example.kind] else {
                // Only for devices that join.
                XCTAssertThrowsError(try Message(bytes), example.name)
                continue
            }
            let mine = try message.encoded()
            XCTAssertEqual(mine.first, example.kind)
            if example.kind == 16 { XCTAssertEqual(mine, bytes) } else {
                XCTAssertEqual(try JSONSerialization.jsonObject(with: mine.dropFirst()) as? NSDictionary,
                               try JSONSerialization.jsonObject(with: content) as? NSDictionary, example.name)
            }
            if [1, 12, 14, 15, 18, 19].contains(example.kind) { XCTAssertEqual(try Message(bytes), message) } else { XCTAssertThrowsError(try Message(bytes)) }
        }
        for bad in ["\u{0C}", "\u{0C}{\"x\": 1}", "\u{0E}{\"id\": \"flat\"}", "\u{0E}{\"id\": \"flat\", \"ok\": true, \"x\": 1}", "\u{13}{}", "\u{00}{}", ""] {
            XCTAssertThrowsError(try Message(Data(bad.utf8)))
        }
    }

    func testLongMessagesAreSplit() {
        let message = Data((0..<200_000).map { UInt8(truncatingIfNeeded: $0) })
        let frames = Frames.contents(of: message)
        XCTAssertEqual(frames.map { $0.first }, [1, 1, 1, 0])
        XCTAssertTrue(frames.allSatisfy { $0.count <= Frames.mostPlain })
        XCTAssertEqual(frames.reduce(Data()) { $0 + $1.dropFirst() }, message)
        XCTAssertEqual(Frames.contents(of: Data([12])), [Data([0, 12])])
    }

    // MARK: Attacks

    func testKeyThatMakesTheSecretZeroIsRefused() {
        var handshake = Handshake(prologue: Data(), me: .init())
        XCTAssertThrowsError(try handshake.mix(.init(), Data(count: 32)))
    }

    func testFramesOnlyArriveAsTheyWereSent() async throws {
        let keys = (Data(repeating: 1, count: 32), Data(repeating: 2, count: 32))
        for attack in ["none", "changed", "repeated", "left out", "swapped", "sent back"] {
            var (cipher, back) = (Cipher(keys.0), Cipher(keys.1))
            var frames = try (0..<3).map { try cipher.seal(Data([0, UInt8($0)])) }
            switch attack {
            case "changed": frames[1][5] ^= 1
            case "repeated": frames[1] = frames[0]
            case "left out": frames.remove(at: 1)
            case "swapped": frames.swapAt(1, 2)
            case "sent back": frames[1] = try back.seal(Data([0, 1]))
            default: break
            }
            let sent = frames
            let studio = try await TestStudio { _, socket in
                try await Frames(socket).write(sent)
                try await Task.sleep(for: .seconds(1))
            }
            let socket = try await open(studio)
            try await socket.use {
                let reader = Frames(socket)
                reader.secure((Cipher(keys.1), Cipher(keys.0)))
                let first = try await reader.read()
                XCTAssertEqual(first, Data([0, 0]))
                let second = await Result { try await reader.read() }
                if attack == "none" { XCTAssertEqual(try second.get(), Data([0, 1])) } else {
                    XCTAssertThrowsError(try second.get(), attack) { XCTAssertEqual($0 as? SyncError, .broken) }
                }
            }
        }
    }

    func testChangedHandshakeFails() async throws {
        for place in [0, 40, 95] {
            let studio = try await TestStudio { studio, socket in
                let frames = Frames(socket)
                var handshake = Handshake(prologue: try await socket.receive(9), me: studio.key)
                var second = try handshake.studioAnswers(try await frames.read())
                second[place] ^= 1
                try await frames.write([second])
                try await Task.sleep(for: .seconds(1))
            }
            await expect(.broken) { try await self.connect(to: studio, pairs: true) }
        }
    }

    func testRefusalsAndStrangers() async throws {
        for reason in [Refusal.version, .pairingClosed, .busy] {
            let studio = try await TestStudio { try await $0.refuse($1, reason.rawValue) }
            await expect(.refused(reason)) { try await self.connect(to: studio, pairs: true) }
        }
        let learned = expectation(description: "the key of the iPhone")
        learned.isInverted = true
        let stranger = try await TestStudio {
            _ = try await $0.shake($1)
            learned.fulfill()
        }
        await expect(.stranger) { try await self.connect(to: stranger, pairs: false) }
        await fulfillment(of: [learned], timeout: 0.5)
    }

    func testBrokenMessageEndsTheSession() async throws {
        let scan = try Outgoing(try scan(bytes: 100))
        let bad: [Message] = [
            .missing, .get(.init(scan: "flat", name: "scan.json", from: -1, count: 1)), .get(.init(scan: "flat", name: "scan.json", from: 0, count: 61441)),
        ]
        for message in bad {
            let studio = try await TestStudio {
                let (frames, _) = try await $0.shake($1)
                try await frames.send(.open(.init(project: "invented", log: "log-1")))
                try await frames.send(message)
                try await Task.sleep(for: .seconds(1))
            }
            await expect(.broken) { _ = try await Session.deliver(scan, over: self.open(studio), me: self.paired(studio)) { _ in } }
        }
    }

    func testOnlyFilesOfTheScanCanBeAskedFor() async throws {
        let scan = try Outgoing(try scan(bytes: 100))
        let answers = expectation(description: "answers")
        let studio = try await TestStudio {
            let (frames, _) = try await $0.shake($1)
            try await frames.send(.open(.init(project: "invented", log: "log-1")))
            _ = try await frames.read()
            for (id, name) in [("flat", "../secret"), ("flat", "/etc/hosts"), ("flat", "draft.json"), ("other", "scan.json"), (nil, "scan.json")] {
                try await frames.send(.get(.init(scan: id, name: name, from: 0, count: 10)))
                let answer = try await frames.read()
                XCTAssertEqual(answer.prefix(2), Data([0, 17]), name)
            }
            answers.fulfill()
            try await frames.send(.scanResult(.init(id: "flat", ok: false)))
            try await Task.sleep(for: .seconds(1))
        }
        try Data("secret".utf8).write(to: root.appending(path: "secret"))
        let result = try await Session.deliver(scan, over: self.open(studio), me: paired(studio)) { _ in }
        XCTAssertFalse(result.ok)
        await fulfillment(of: [answers], timeout: 1)
    }

    // MARK: Identity

    func testKeyStaysAndStudiosCanBeRemoved() async throws {
        let first = try store.load()
        XCTAssertEqual(try store.load(), first)
        let link = await link()
        let studio = PairedStudio(key: "ab", since: Date(timeIntervalSince1970: 0), address: "studio.example.com")
        try await link.add(studio)
        XCTAssertEqual(try store.load().paired, [studio])
        XCTAssertEqual(try store.load().secret, first.secret)
        try await link.remove(studio)
        XCTAssertEqual(try store.load(), first)

        var found: CFTypeRef?
        SecItemCopyMatching([kSecClass: kSecClassGenericPassword, kSecAttrService: store.service, kSecReturnAttributes: true] as CFDictionary, &found)
        let item = try XCTUnwrap(found as? [CFString: Any])
        XCTAssertEqual(item[kSecAttrAccessible] as? String, kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly as String)
        XCTAssertNotEqual(item[kSecAttrSynchronizable] as? Bool, true)
    }

    func testAddresses() {
        for (address, shown) in [("studio.example.com", "studio.example.com:45832"), (" 192.0.2.1:80 ", "192.0.2.1:80")] {
            XCTAssertEqual(Finder.endpoint(address).map { "\($0)" }, shown)
        }
        for bad in ["", ":80", "a:", "a:0", "a:65536", "a:-1", "a:1:2", "a b"] { XCTAssertNil(Finder.endpoint(bad), bad) }
    }

    // MARK: Pairing

    @MainActor
    func testPairingNeedsAYesOnBothSides() async throws {
        for (mine, theirs) in [(true, true), (true, false), (false, true)] {
            let link = link()
            let studio = try await TestStudio { studio, socket in
                let (frames, _) = try await studio.shake(socket)
                _ = try await studio.startPairing(frames)
                try await frames.write([theirs ? Data([1, 0]) : Data([0])])
                let answer = try await frames.read()
                XCTAssertEqual(answer, mine ? Data([1, 2]) : Data([0]))
            }
            let pairing = Pairing(link)
            pairing.connect(to: studio.address)
            // A no of the Studio may come before the user has answered.
            try await until { if case .comparing = pairing.state { true } else { pairing.state == .failed(.ended) } }
            pairing.answer(mine)
            try await until { pairing.state == (mine && theirs ? .paired : .failed(mine ? .ended : pairing.state == .failed(.ended) ? .ended : .different)) }
            XCTAssertEqual(link.paired.map(\.key), mine && theirs ? [studio.publicKey] : [])
            XCTAssertEqual(try store.load().paired.map(\.address), mine && theirs ? [studio.address] : [])
            for paired in link.paired { try link.remove(paired) }
        }
    }

    @MainActor
    func testBothSidesShowTheSameCodeAndALieIsNoticed() async throws {
        for lies in [false, true] {
            var code = ""
            let studio = try await TestStudio { studio, socket in
                let shown = try await studio.startPairing(try await studio.shake(socket).0, lies: lies)
                await MainActor.run { code = shown }
                try await Task.sleep(for: .seconds(2))
            }
            let pairing = Pairing(link())
            pairing.connect(to: studio.address)
            try await until { pairing.state != .connecting && !code.isEmpty }
            XCTAssertEqual(pairing.state, lies ? .failed(.noAnswer) : .comparing(code))
            pairing.cancel()
        }
    }

    // MARK: Transfer

    func testFileLargerThanOnePieceArrivesAndMissingOnesAreNoticed() async throws {
        let folder = try scan(bytes: 3 * Message.Get.most + 17)
        let scan = try Outgoing(folder)
        XCTAssertEqual(scan.offer.files.map(\.name), ["mesh.ply", "photos/0001.jpg", "depth/0001.png", "scan.json"])
        let target = root.appending(path: "target")
        let studio = try await TestStudio { _ = try await $0.fetch(try await $0.shake($1).0, into: target) }
        let result = try await Session.deliver(scan, over: self.open(studio), me: paired(studio)) { _ in }
        XCTAssertTrue(result.ok)
        for file in scan.offer.files {
            XCTAssertEqual(try Data(contentsOf: target.appending(path: file.name)), try Data(contentsOf: folder.url.appending(path: file.name)))
        }

        try Data().write(to: folder.url.appending(path: "depth/0001.png"))
        XCTAssertThrowsError(try Outgoing(folder))
        try FileManager.default.removeItem(at: folder.url.appending(path: "scan.json"))
        XCTAssertThrowsError(try Outgoing(folder))
    }

    @MainActor
    func testTransferGoesOnAfterEveryCut() async throws {
        let folder = try scan(bytes: 10 * Message.Get.most)
        let target = root.appending(path: "target")
        var all: [Int] = []
        let studio = try await TestStudio {
            let pieces = try await $0.fetch(try await $0.shake($1).0, into: target, pieces: 4)
            await MainActor.run { all.append(pieces) }
        }
        let link = link()
        try link.add(PairedStudio(key: studio.publicKey, since: .now, address: studio.address))
        link.open()
        link.send(folder)
        try await until { link.states["flat"] == .arrived }
        // 10 of the mesh and 1 of each other file. Nothing is sent twice.
        try await until { all.reduce(0, +) >= 13 }
        XCTAssertEqual(all, [4, 4, 4, 1])
        for name in ["mesh.ply", "scan.json"] {
            XCTAssertEqual(try Data(contentsOf: target.appending(path: name)), try Data(contentsOf: folder.url.appending(path: name)))
        }
        XCTAssertEqual(self.link().states["flat"], .arrived)
    }

    @MainActor
    func testUnpairedAndRefusedScansSayWhy() async throws {
        let folder = try scan(bytes: 100)
        let target = root.appending(path: "target")
        let refusing = try await TestStudio { _ = try await $0.fetch(try await $0.shake($1).0, into: target, refuses: "damaged") }
        let strange = try await TestStudio { _ = try await $0.fetch(try await $0.shake($1).0, into: target, refuses: "from later") }
        let unpaired = try await TestStudio { try await $0.shake($1).0.send(.unpaired) }
        let link = link()
        link.open()
        link.send(folder)
        XCTAssertEqual(link.states["flat"], .queued)
        try await until { link.states["flat"] == .failed(.unpaired) }
        for (studio, problem) in [(refusing, StudioLink.Problem.damaged), (strange, .refused), (unpaired, .unpaired)] {
            try link.add(PairedStudio(key: studio.publicKey, since: .now, address: studio.address))
            link.send(folder)
            try await until { link.states["flat"] == .failed(problem) }
            if problem == .unpaired { XCTAssertEqual(link.paired, []) } else { try link.remove(link.paired[0]) }
        }
    }

    @MainActor
    func testAFullStudioSaysSoAndGoesOn() async throws {
        let folder = try scan(bytes: 100)
        let target = root.appending(path: "target")
        let studio = try await TestStudio { _ = try await $0.fetch(try await $0.shake($1).0, into: target, waits: true) }
        let link = link()
        try link.add(PairedStudio(key: studio.publicKey, since: .now, address: studio.address))
        link.open()
        link.send(folder)
        try await until { link.states["flat"] == .blocked(0) }
        try await until { link.states["flat"] == .arrived }
    }

    func testAStudioThatIsGoneHoldsNobodyUp() async throws {
        let studio = try await TestStudio { _ = try await $0.shake($1) }
        // Nobody answers in this network, which is only for documents.
        let gone = NWEndpoint.hostPort(host: "192.0.2.1", port: 45832)
        let start = ContinuousClock.now
        var answers = Socket.open([gone, studio.endpoint]).makeAsyncIterator()
        let first = await answers.next()
        XCTAssertEqual(first?.0, studio.endpoint)
        XCTAssertLessThan(start.duration(to: .now), .seconds(1))
        let second = await answers.next()
        XCTAssertNil(second?.0)
    }

    /// Cancelling before the connection has started must not leave anyone waiting.
    func testClosedSocketDoesNotOpen() async throws {
        let socket = Socket(to: .hostPort(host: "192.0.2.1", port: 45832))
        socket.close()
        let start = ContinuousClock.now
        await expect(.closed) { try await socket.open() }
        XCTAssertLessThan(start.duration(to: .now), .seconds(1))
    }

    // MARK: Helpers

    @MainActor
    private func link() -> StudioLink { StudioLink(store: store, settings: settings, root: root) }

    private func paired(_ studio: TestStudio) -> Identity { Identity(paired: [PairedStudio(key: studio.publicKey, since: .now)]) }

    private func open(_ studio: TestStudio) async throws -> Socket {
        let socket = Socket(to: studio.endpoint)
        try await socket.open()
        return socket
    }

    private func connect(to studio: TestStudio, pairs: Bool) async throws {
        let socket = try await open(studio)
        _ = try await socket.use { try await Frames.connect(socket, me: .init(), pairs: pairs, knows: { _ in false }) }
    }

    private func expect(_ error: SyncError, line: UInt = #line, _ work: () async throws -> Void) async {
        do {
            try await work()
            XCTFail("no error", line: line)
        } catch let found { XCTAssertEqual(found as? SyncError, error, line: line) }
    }

    @MainActor
    private func until(line: UInt = #line, _ holds: () -> Bool) async throws {
        for _ in 0..<500 {
            if holds() { return }
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTFail("took too long", line: line)
    }

    /// The invented sample with a mesh of so many bytes that is noise.
    private func scan(bytes: Int) throws -> ScanFolder {
        let folder = ScanFolder(url: root.appending(path: "flat"))
        for name in ["photos", "depth"] { try FileManager.default.createDirectory(at: folder.url.appending(path: name), withIntermediateDirectories: true) }
        try FileManager.default.copyItem(at: HomeView.sample.url.appending(path: "scan.json"), to: folder.url.appending(path: "scan.json"))
        try Data([1]).write(to: folder.url.appending(path: "photos/0001.jpg"))
        try Data([2]).write(to: folder.url.appending(path: "depth/0001.png"))
        try Data((0..<bytes).map { _ in UInt8.random(in: 0...255) }).write(to: folder.url.appending(path: "mesh.ply"))
        return folder
    }
}

private extension Data {
    init(hex: String) {
        self.init(stride(from: 0, to: hex.count, by: 2).map { UInt8(hex.dropFirst($0).prefix(2), radix: 16)! })
    }
}

private extension Result where Failure == Error {
    init(_ work: () async throws -> Success) async {
        do { self = .success(try await work()) } catch { self = .failure(error) }
    }
}
