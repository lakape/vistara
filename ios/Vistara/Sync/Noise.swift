import CryptoKit
import Foundation

enum SyncError: Error, Equatable {
    /// The other side broke the protocol. Never says what was received.
    case broken
    /// The connection ended, or there was no answer.
    case closed
    case refused(Refusal)
    /// The Studio that answered is not paired with this iPhone. It has not learned who asked.
    case stranger
    /// The Studio with this key does not know this iPhone any more.
    case unpaired(String)
}

/// What the Studio answers in one byte before anything is encrypted. Only a hint for the user: anyone could have sent it.
enum Refusal: UInt8 { case version = 1, pairingClosed, busy }

extension Data {
    var hex: String { map { String(format: "%02x", $0) }.joined() }
}

/// One direction of an encrypted connection: ChaCha20-Poly1305 with a counter as nonce.
/// A frame that is changed, repeated, left out or out of order does not decrypt.
struct Cipher {
    static let tag = 16
    private let key: SymmetricKey
    private var count: UInt64 = 0

    init(_ key: some ContiguousBytes) { self.key = SymmetricKey(data: key) }

    private mutating func nonce() throws -> ChaChaPoly.Nonce {
        guard count < .max else { throw SyncError.broken }
        defer { count += 1 }
        return try ChaChaPoly.Nonce(data: Data(count: 4) + withUnsafeBytes(of: count.littleEndian) { Data($0) })
    }

    mutating func seal(_ plain: Data, _ extra: Data = Data()) throws -> Data {
        let box = try ChaChaPoly.seal(plain, using: key, nonce: nonce(), authenticating: extra)
        // A new value, because a slice does not start at 0.
        return Data(box.ciphertext) + box.tag
    }

    mutating func open(_ text: Data, _ extra: Data = Data()) throws -> Data {
        guard text.count >= Self.tag else { throw SyncError.broken }
        do {
            let box = try ChaChaPoly.SealedBox(nonce: nonce(), ciphertext: text.dropLast(Self.tag), tag: text.suffix(Self.tag))
            return try ChaChaPoly.open(box, using: key, authenticating: extra)
        } catch { throw SyncError.broken }
    }
}

/// Noise_XX_25519_ChaChaPoly_SHA256 (noiseprotocol.org) from the side that connects: writes, reads, writes.
struct Handshake {
    typealias Key = Curve25519.KeyAgreement.PrivateKey

    let me: Key
    let ephemeral: Key
    private(set) var chain = Data("Noise_XX_25519_ChaChaPoly_SHA256".utf8)
    /// Covers everything both sides have seen, so it differs as soon as someone in the middle changes anything.
    private(set) var hash: Data
    private var cipher: Cipher?

    /// The ephemeral key is only given in tests.
    init(prologue: Data, me: Key, ephemeral: Key = Key()) {
        (self.me, self.ephemeral) = (me, ephemeral)
        hash = Data(SHA256.hash(data: chain + prologue))
    }

    mutating func first() throws -> Data {
        let message = ephemeral.publicKey.rawRepresentation
        mixHash(message)
        return message + (try seal(Data()))
    }

    /// Returns the key of the Studio and the last message. What answered may still be the wrong one.
    mutating func answer(_ message: Data) throws -> (studio: Data, reply: Data) {
        guard message.count == 96 else { throw SyncError.broken }
        let theirs = Data(message.prefix(32))
        mixHash(theirs)
        try mix(ephemeral, theirs)
        let studio = try open(message.dropFirst(32).prefix(48))
        try mix(ephemeral, studio)
        guard try open(message.suffix(16)).isEmpty else { throw SyncError.broken }
        let key = try seal(me.publicKey.rawRepresentation)
        try mix(me, theirs)
        return (studio, key + (try seal(Data())))
    }

    /// The first is for what the device sends.
    func split() -> (Cipher, Cipher) {
        let keys = Self.derive(chain, Data())
        return (Cipher(keys.prefix(32)), Cipher(keys.suffix(32)))
    }

    // MARK: Steps, also used by the Studio of the tests

    mutating func mixHash(_ data: Data) { hash = Data(SHA256.hash(data: hash + data)) }

    mutating func mix(_ mine: Key, _ theirs: Data) throws {
        // CryptoKit refuses a key that makes the secret zero.
        guard let key = try? Curve25519.KeyAgreement.PublicKey(rawRepresentation: theirs),
              let secret = try? mine.sharedSecretFromKeyAgreement(with: key) else { throw SyncError.broken }
        let keys = Self.derive(chain, secret.withUnsafeBytes { Data($0) })
        (chain, cipher) = (keys.prefix(32), Cipher(keys.suffix(32)))
    }

    mutating func seal(_ plain: Data) throws -> Data {
        let text = try cipher?.seal(plain, hash) ?? plain
        mixHash(text)
        return text
    }

    mutating func open(_ text: Data) throws -> Data {
        let plain = try cipher?.open(text, hash) ?? text
        mixHash(text)
        return plain
    }

    /// 2 keys of 32 bytes.
    private static func derive(_ salt: Data, _ input: Data) -> Data {
        HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: input), salt: salt, outputByteCount: 64).withUnsafeBytes { Data($0) }
    }
}
