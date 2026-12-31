import Foundation
import UniformTypeIdentifiers
import CoreTransferable

/// One scan on disk. While it is recorded, draft.json holds the rooms so far and frames.jsonl one photo per line.
/// scan.json comes last and says that the scan is complete.
struct ScanFolder: Identifiable, Hashable {
    let url: URL
    var id: String { url.lastPathComponent }

    static let root = URL.documentsDirectory.appending(path: "scans")
    private var file: URL { url.appending(path: "scan.json") }
    private var draft: URL { url.appending(path: "draft.json") }
    private var frames: URL { url.appending(path: "frames.jsonl") }
    private var mesh: URL { url.appending(path: "mesh.ply") }
    private var starts: URL { url.appending(path: "rooms.json") }
    /// What this iPhone made of the scan. Not a part of it: neither sent nor shared.
    var cache: URL { url.appending(path: "cache") }
    private static let files = FileManager.default

    private static let dates: DateFormatter = {
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "yyyyMMdd-HHmmss"
        return format
    }()
    var date: Date? { Self.dates.date(from: id) }

    static func create(in root: URL = root, at date: Date = .now) throws -> ScanFolder {
        let folder = ScanFolder(url: root.appending(path: dates.string(from: date)))
        for name in ["photos", "depth"] {
            try files.createDirectory(at: folder.url.appending(path: name), withIntermediateDirectories: true)
        }
        // A scan never leaves the phone on its own, also not in a cloud backup.
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        var root = root
        try root.setResourceValues(values)
        return folder
    }

    static func all(in root: URL = root) -> [ScanFolder] {
        ((try? files.contentsOfDirectory(atPath: root.path)) ?? []).filter { !$0.hasPrefix(".") }.sorted(by: >)
            .map { ScanFolder(url: root.appending(path: $0)) }
    }

    /// Completes what a crash or an empty battery interrupted, and clears files left from sharing.
    static func recover(in root: URL = root) {
        for file in (try? files.contentsOfDirectory(at: .temporaryDirectory, includingPropertiesForKeys: nil)) ?? []
        where ["zip", "stl", "3mf", "sharing", "rebuild"].contains(file.pathExtension) {
            try? files.removeItem(at: file)
        }
        // Only what the app recorded itself: finish() removes an empty folder, and the Files app can put anything here.
        for folder in all(in: root) where folder.date != nil { _ = try? folder.finish() }
    }

    func read() throws -> Scan { try Scan.read(Data(contentsOf: file)) }
    func readMesh() -> Mesh? { (try? Data(contentsOf: mesh, options: .mappedIfSafe)).flatMap(Mesh.init(ply:)) }

    func save(draft scan: Scan) throws { try scan.valid().data().write(to: draft, options: .atomic) }
    func save(_ mesh: Mesh) throws { try mesh.ply.write(to: self.mesh, options: .atomic) }

    /// The first photo of each room of a scan without LiDAR. Only the map on the iPhone needs it, so it is not sent.
    var roomStarts: [String] { (try? JSONDecoder().decode([String].self, from: Data(contentsOf: starts))) ?? [] }
    func save(roomStarts: [String]) throws { try JSONEncoder().encode(roomStarts).write(to: starts, options: .atomic) }

    /// The line follows its files, so it never names one that is missing.
    func add(_ frame: Scan.Frame, photo: Data, depth: Data?) throws {
        try photo.write(to: url.appending(path: frame.photo), options: .atomic)
        if let depth, let name = frame.depth { try depth.write(to: url.appending(path: name), options: .atomic) }
        let line = try JSONEncoder().encode(frame) + Data("\n".utf8)
        if !Self.files.fileExists(atPath: frames.path) { try Data().write(to: frames) }
        let handle = try FileHandle(forWritingTo: frames)
        defer { try? handle.close() }
        try handle.seekToEnd()
        try handle.write(contentsOf: line)
    }

    /// Nil if nothing was recorded, and the folder is gone.
    @discardableResult
    func finish() throws -> Scan? {
        if !Self.files.fileExists(atPath: file.path) {
            var scan = (try? Scan.read(Data(contentsOf: draft))) ?? Scan(id: id)
            scan.id = id
            scan.hasMesh = Self.files.fileExists(atPath: mesh.path)
            scan.frames = ((try? Data(contentsOf: frames)) ?? Data()).split(separator: UInt8(ascii: "\n"))
                .compactMap { try? JSONDecoder().decode(Scan.Frame.self, from: $0) }
            if scan.rooms.isEmpty && scan.frames.isEmpty && !scan.hasMesh {
                try delete()
                return nil
            }
            try scan.valid().data().write(to: file, options: .atomic)
        }
        try? Self.files.removeItem(at: draft)
        try? Self.files.removeItem(at: frames)
        return try read()
    }

    /// Makes a scan of photos that were taken before. `load` gives one after the other, nil for one that cannot be read.
    /// Nil if none can be read. Nothing stays if it is cancelled or fails.
    static func gather(_ count: Int, in root: URL = root, read: @MainActor (Int) -> Void = { _ in },
                       load: (Int) async throws -> Data?) async throws -> ScanFolder? {
        let folder = try create(in: root)
        do {
            var names: [String] = []
            for i in 0..<count {
                try Task.checkCancellation()
                if let photo = try await load(i).flatMap({ data in autoreleasepool { Picture.imported(data) } }) {
                    let name = "photos/\(String(format: "%04d", i + 1)).jpg"
                    try photo.write(to: folder.url.appending(path: name), options: .atomic)
                    names.append(name)
                }
                await read(i + 1)
            }
            guard !names.isEmpty else {
                try folder.delete()
                return nil
            }
            try Scan(id: folder.id, loose: names).data().write(to: folder.file, options: .atomic)
            return folder
        } catch {
            try? folder.delete()
            throw error
        }
    }

    func delete() throws { try Self.files.removeItem(at: url) }

    /// A copy of the folder as one file, for the share sheet, without what only this iPhone needs.
    func zip() throws -> URL {
        let target = URL.temporaryDirectory.appending(path: "vistara-\(id).zip")
        // The copy shares its blocks with the scan, so it needs hardly any space.
        let outer = URL.temporaryDirectory.appending(path: "\(UUID().uuidString).sharing")
        defer { try? Self.files.removeItem(at: outer) }
        try Self.files.createDirectory(at: outer, withIntermediateDirectories: true)
        let copy = ScanFolder(url: outer.appending(path: id))
        try Self.files.copyItem(at: url, to: copy.url)
        for own in [copy.starts, copy.cache] where Self.files.fileExists(atPath: own.path) { try Self.files.removeItem(at: own) }
        var failure: NSError?
        var result = Result<URL, Error>.success(target)
        NSFileCoordinator().coordinate(readingItemAt: copy.url, options: .forUploading, error: &failure) { zipped in
            result = Result {
                try? Self.files.removeItem(at: target)
                try Self.files.moveItem(at: zipped, to: target)
                return target
            }
        }
        if let failure { throw failure }
        return try result.get()
    }

    static var freeSpace: Int64 {
        let values = try? URL.documentsDirectory.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        return values?.volumeAvailableCapacityForImportantUsage ?? .max
    }
}

extension ScanFolder: Transferable {
    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(exportedContentType: .zip) { SentTransferredFile(try $0.zip()) }
    }
}
