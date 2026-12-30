import CryptoKit
import XCTest
@testable import Vistara

/// What the scan app hands the part made with Unity. The key of the iPhone must not stay behind or end up where others can read it.
final class HomeTests: XCTestCase {
    private var folder: HomeFolder!
    private var file: URL { folder.url.appending(path: "identity/identity.json") }
    private let old = PairedStudio(key: String(repeating: "ab", count: 32), since: Date(timeIntervalSince1970: 1_800_000_000), address: "192.0.2.7")

    override func setUpWithError() throws {
        folder = HomeFolder(url: URL.temporaryDirectory.appending(path: UUID().uuidString).appending(path: "home"))
    }

    override func tearDownWithError() throws { try? FileManager.default.removeItem(at: folder.url.deletingLastPathComponent()) }

    /// Identity.cs refuses a name it does not know, and needs these.
    func testTheKeyIsWrittenAsIdentityCsReadsIt() throws {
        let me = Identity(paired: [old])
        try folder.lend(me)
        let content = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? NSDictionary)
        XCTAssertEqual(content, ["secret": me.secret.hex, "paired": [["key": old.key, "kind": "studio", "since": "2027-01-15"]]])
        XCTAssertEqual(me.secret.hex.count, 64)
        XCTAssertNil(me.secret.hex.rangeOfCharacter(from: CharacterSet(charactersIn: "0123456789abcdef").inverted))
    }

    func testOnlyThisAppCanReadTheKey() throws {
        try folder.lend(Identity(paired: [old]))
        func permissions(_ url: URL) throws -> Int? { try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int }
        XCTAssertEqual(try permissions(file.deletingLastPathComponent()), 0o700)
        XCTAssertEqual(try permissions(file), 0o600)
        XCTAssertEqual(try folder.url.resourceValues(forKeys: [.isExcludedFromBackupKey]).isExcludedFromBackup, true)
        // The Files app shows Documents.
        let real = HomeFolder.standard.url.standardizedFileURL.path
        XCTAssertFalse(real.hasPrefix(URL.documentsDirectory.standardizedFileURL.path))
        XCTAssertTrue(real.hasPrefix(URL.applicationSupportDirectory.standardizedFileURL.path))
    }

    func testTheKeyIsGoneAfterwardsAndTheProjectStays() throws {
        let project = folder.url.appending(path: "projects/invented")
        try FileManager.default.createDirectory(at: project, withIntermediateDirectories: true)
        XCTAssertFalse(folder.hasProject)
        try Data("{}".utf8).write(to: project.appending(path: "sync.json"))
        let me = Identity(paired: [old])
        try folder.lend(me)
        XCTAssertTrue(folder.isLent)
        XCTAssertEqual(try folder.takeBack(me), [])
        XCTAssertFalse(folder.isLent)
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        XCTAssertTrue(folder.hasProject)
    }

    /// Also if the file is damaged or the keychain does not answer.
    func testTheKeyIsAlwaysDeleted() throws {
        try folder.lend(Identity(paired: [old]))
        XCTAssertEqual(try folder.takeBack(nil), [])
        XCTAssertFalse(folder.isLent)
        let me = Identity()
        try folder.lend(me)
        try Data("{".utf8).write(to: file)
        XCTAssertEqual(try folder.takeBack(me), [])
        XCTAssertFalse(folder.isLent)
    }

    func testAStudioPairedInTheHomeIsNotLost() throws {
        let me = Identity(paired: [old]), new = String(repeating: "cd", count: 32)
        func write(_ secret: String) throws {
            let paired = [["key": old.key, "kind": "studio", "since": "2027-01-15"], ["key": new, "kind": "studio", "since": "2027-02-03"]]
            try JSONSerialization.data(withJSONObject: ["secret": secret, "paired": paired]).write(to: file)
        }
        try folder.lend(me)
        try write(me.secret.hex)
        let found = try folder.takeBack(me)
        XCTAssertEqual(found.map(\.key), [new])
        XCTAssertEqual(found.first?.since, ISO8601DateFormatter().date(from: "2027-02-03T00:00:00Z"))
        // The pairings of another key are worth nothing.
        try folder.lend(me)
        try write(Identity().secret.hex)
        XCTAssertEqual(try folder.takeBack(me), [])
    }

    /// The search runs while the home is connected. A Studio that heard the key would end that connection.
    func testTheSearchKnowsTheStudioAndNeverSaysWhoAsks() async throws {
        let heard = expectation(description: "the key of the iPhone")
        heard.isInverted = true
        let studio = try await TestStudio { studio, socket in
            _ = try await studio.shake(socket)
            heard.fulfill()
        }
        func asks(_ me: Identity) async throws -> Bool {
            let socket = Socket(to: studio.endpoint)
            try await socket.open()
            XCTAssertEqual(socket.address, studio.address)
            return await Scout.isMine(socket, me)
        }
        let isMine = try await asks(Identity(paired: [PairedStudio(key: studio.publicKey, since: .now)]))
        XCTAssertTrue(isMine)
        let isStranger = try await asks(Identity(paired: [old]))
        XCTAssertFalse(isStranger)
        await fulfillment(of: [heard], timeout: 0.5)
    }
}
