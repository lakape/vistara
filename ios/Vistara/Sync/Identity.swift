import CryptoKit
import Foundation
import Security

/// Has no name: what the user sees is the day.
struct PairedStudio: Codable, Equatable, Identifiable {
    /// In hexadecimal.
    var key: String
    var since: Date
    /// If the user has typed it. Others are found by their service.
    var address: String?
    var id: String { key }
}

/// The key of this iPhone and the Studios it is paired with. Lies in the keychain, only on this device and in no backup.
struct Identity: Codable, Equatable {
    var secret = Handshake.Key().rawRepresentation
    var paired: [PairedStudio] = []

    func key() throws -> Handshake.Key { try Handshake.Key(rawRepresentation: secret) }
    func knows(_ key: String) -> Bool { paired.contains { $0.key == key } }
}

struct IdentityStore {
    struct Unavailable: Error {}

    var service = "app.vistara.studio"
    private var item: [CFString: Any] { [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: "identity"] }

    /// Creates the key on the first start. Whatever else goes wrong is an error: a new key would silently lose every pairing.
    func load() throws -> Identity {
        var found: CFTypeRef?
        switch SecItemCopyMatching(item.merging([kSecReturnData: true]) { $1 } as CFDictionary, &found) {
        case errSecSuccess:
            guard let data = found as? Data else { throw Unavailable() }
            return try JSONDecoder().decode(Identity.self, from: data)
        case errSecItemNotFound:
            let new = Identity()
            let content: [CFString: Any] = [
                kSecValueData: try JSONEncoder().encode(new), kSecAttrAccessible: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
            ]
            guard SecItemAdd(item.merging(content) { $1 } as CFDictionary, nil) == errSecSuccess else { throw Unavailable() }
            return new
        default: throw Unavailable()
        }
    }

    func save(_ identity: Identity) throws {
        let content = [kSecValueData: try JSONEncoder().encode(identity)]
        guard SecItemUpdate(item as CFDictionary, content as CFDictionary) == errSecSuccess else { throw Unavailable() }
    }

    func delete() { SecItemDelete(item as CFDictionary) }
}
