import Foundation

/// The messages of docs/sync.md that a device needs that only sends scans.
enum Message: Equatable {
    case open(Open)
    case ping
    case scanOffer(ScanOffer)
    case scanResult(ScanResult)
    case get(Get)
    case data(from: Int64, size: Int64, content: Data)
    case missing
    case unpaired
    case scanWaits(ScanWaits)

    struct Open: Codable, Equatable { var project, log: String }

    struct ScanOffer: Codable, Equatable {
        struct File: Codable, Equatable {
            var name: String
            var size: Int64
            /// SHA-256 in hexadecimal.
            var hash: String
        }
        var id: String
        var files: [File]
    }

    struct ScanResult: Codable, Equatable {
        /// Other ones may come with a newer Studio.
        enum Reason: String { case unfit, taken, damaged, newer }
        var id: String
        var ok: Bool
        var reason: String?
    }

    /// The Studio cannot write to its disk. It goes on by itself as soon as it can.
    struct ScanWaits: Codable, Equatable { var id: String }

    /// Without a scan it asks for an asset of the project, and this iPhone has none.
    struct Get: Codable, Equatable {
        static let most = 61440
        var scan: String?
        var name: String
        var from: Int64
        var count: Int
    }

    /// 1 byte with the kind, then JSON, except for data.
    func encoded() throws -> Data {
        func json(_ kind: UInt8, _ value: some Encodable) throws -> Data { try Data([kind]) + JSONEncoder().encode(value) }
        switch self {
        case .open(let open): return try json(1, open)
        case .ping: return Data([12]) + Data("{}".utf8)
        case .scanOffer(let offer): return try json(13, offer)
        case .scanResult(let result): return try json(14, result)
        case .get(let get): return try json(15, get)
        case .data(let from, let size, let content):
            var data = Data(capacity: 17 + content.count)
            data.append(16)
            for number in [from, size] { withUnsafeBytes(of: number.bigEndian) { data.append(contentsOf: $0) } }
            return data + content
        case .missing: return Data([17]) + Data("{}".utf8)
        case .unpaired: return Data([18]) + Data("{}".utf8)
        case .scanWaits(let waits): return try json(19, waits)
        }
    }

    /// Everything a Studio has no reason to send ends the connection.
    init(_ bytes: Data) throws {
        let content = Data(bytes.dropFirst())
        /// Optional fields may be missing. Others than these may not be there.
        func json<T: Decodable>(_ type: T.Type, _ fields: Set<String>) throws -> T {
            guard let object = try? JSONSerialization.jsonObject(with: content) as? [String: Any], fields.isSuperset(of: object.keys),
                  let value = try? JSONDecoder().decode(type, from: content) else { throw SyncError.broken }
            return value
        }
        struct Empty: Decodable {}
        switch bytes.first {
        case 1: self = .open(try json(Open.self, ["project", "log"]))
        case 12:
            _ = try json(Empty.self, [])
            self = .ping
        case 14: self = .scanResult(try json(ScanResult.self, ["id", "ok", "reason"]))
        case 15: self = .get(try json(Get.self, ["scan", "name", "from", "count"]))
        case 18:
            _ = try json(Empty.self, [])
            self = .unpaired
        case 19: self = .scanWaits(try json(ScanWaits.self, ["id"]))
        default: throw SyncError.broken
        }
    }
}
