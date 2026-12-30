import CryptoKit
import Foundation

/// Reads a file in pieces, so that memory does not grow with its size.
final class FileReader {
    struct Failure: Error {}

    private let file: Int32
    let size: Int64

    init(_ url: URL) throws {
        file = Darwin.open(url.path, O_RDONLY | O_NOFOLLOW)
        guard file >= 0 else { throw Failure() }
        var info = stat()
        guard fstat(file, &info) == 0, info.st_mode & S_IFMT == S_IFREG else {
            Darwin.close(file)
            throw Failure()
        }
        size = info.st_size
    }

    deinit { Darwin.close(file) }

    /// Shorter only at the end of the file.
    func read(at place: Int64, count: Int) throws -> Data {
        let count = Int(max(0, min(Int64(count), size - place)))
        var data = Data(count: count)
        var done = 0
        while done < count {
            let read = data.withUnsafeMutableBytes { pread(file, $0.baseAddress! + done, count - done, place + Int64(done)) }
            guard read > 0 else { throw Failure() }
            done += read
        }
        return data
    }

    func hash() throws -> String {
        var hash = SHA256()
        var at: Int64 = 0
        while at < size {
            try Task.checkCancellation()
            let piece = try read(at: at, count: 1 << 20)
            hash.update(data: piece)
            at += Int64(piece.count)
        }
        return Data(hash.finalize()).hex
    }
}

/// A complete scan on its way to the Studio. Does not change, so it can be offered again after a lost connection.
struct Outgoing {
    enum Problem: Error { case incomplete, tooLarge }

    let folder: URL
    let offer: Message.ScanOffer
    let total: Int64
    /// The bytes of the files before each file. The Studio asks for them in this order.
    let before: [String: Int64]

    /// Reads every file once for its hash.
    init(_ folder: ScanFolder) throws {
        self.folder = folder.url
        guard let scan = try? folder.read() else { throw Problem.incomplete }
        var files: [Message.ScanOffer.File] = []
        var before: [String: Int64] = [:]
        var total: Int64 = 0
        let names = Self.files(of: scan)
        guard names.count <= 10_000 else { throw Problem.tooLarge }
        for name in names {
            guard Self.isAllowed(name), let file = try? FileReader(folder.url.appending(path: name)), file.size > 0 else { throw Problem.incomplete }
            before[name] = total
            total += file.size
            guard file.size <= (name == Self.last ? 16 << 20 : 4 << 30), total <= 16 << 30 else { throw Problem.tooLarge }
            do { files.append(.init(name: name, size: file.size, hash: try file.hash())) } catch is FileReader.Failure { throw Problem.incomplete }
        }
        (offer, self.before, self.total) = (.init(id: scan.id, files: files), before, total)
    }

    private static let last = "scan.json"

    /// Everything the scan consists of, scan.json last.
    static func files(of scan: Scan) -> [String] {
        var seen = Set<String>()
        return ((scan.hasMesh ? ["mesh.ply"] : []) + scan.frames.map(\.photo) + scan.frames.compactMap(\.depth) + (scan.loose ?? []) + [last]).filter { seen.insert($0).inserted }
    }

    /// As in core/src/Rules.cs.
    private static func isAllowed(_ name: String) -> Bool {
        name == last || name == "mesh.ply" || name.wholeMatch(of: #/photos/[0-9a-z\-]{1,64}\.jpg|depth/[0-9a-z\-]{1,64}\.png/#) != nil
    }
}
