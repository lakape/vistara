import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Copies files that another app hands over into the folder of the home, where Inbox.cs finds them, like Door.java on Android. So Unity never
/// opens the file of another app itself. One file after the other.
actor Door {
    /// The key of the text that says why a file was not taken.
    enum Refusal: String, Error {
        case unknown = "phone.share.unknown"
        case tooLarge = "home.share.too_large"
        case notSaved = "home.share.not_saved"
        case noHome = "home.share.no_home"
    }

    private static let mostBytes = 256 << 20, mostPixels = 1 << 27, largest = 2048
    private static let files = FileManager.default

    private let home: HomeFolder
    /// Where iOS puts a copy that is only for this app.
    private let copies: URL
    /// What nobody has looked into yet, and what is being read right now.
    private let waiting, trying: URL
    private var last = 0

    init(_ home: HomeFolder, copies: URL = .documentsDirectory.appending(path: "Inbox")) {
        (self.home, self.copies) = (home, copies)
        (waiting, trying) = (home.url.appending(path: "waiting"), home.url.appending(path: "trying"))
        // Whatever ended the app while this was being read must not end it again.
        try? Self.files.removeItem(at: trying)
    }

    /// Keeps a copy without looking into it. `isWanted` is false if there is nowhere to put it.
    func keep(_ file: URL, isWanted: Bool = true) throws {
        let isLent = file.startAccessingSecurityScopedResource()
        defer { if isLent { file.stopAccessingSecurityScopedResource() } }
        defer { removeCopy(file) }
        guard isWanted else { throw Refusal.noHome }
        var problem: NSError?
        var result = Result<Void, Error>.failure(Refusal.unknown)
        // Loads a file that only lies in iCloud so far.
        NSFileCoordinator().coordinate(readingItemAt: file, options: .withoutChanges, error: &problem) { from in
            result = Result { try copy(from, called: file.lastPathComponent) }
        }
        try result.get()
    }

    private func copy(_ file: URL, called name: String) throws {
        let about = try file.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
        guard about.isRegularFile == true, let size = about.fileSize else { throw Refusal.unknown }
        guard size <= Self.mostBytes else { throw Refusal.tooLarge }
        try saving {
            try home.prepare()
            let lot = trying.appending(path: number())
            defer { try? Self.files.removeItem(at: lot) }
            try Self.files.createDirectory(at: lot, withIntermediateDirectories: true)
            try Self.files.copyItem(at: file, to: lot.appending(path: Self.plain(name)))
            try Self.files.createDirectory(at: waiting, withIntermediateDirectories: true)
            try Self.files.moveItem(at: lot, to: waiting.appending(path: lot.lastPathComponent))
        }
    }

    /// Every other file belongs to somebody else and stays.
    private func removeCopy(_ file: URL) {
        let folder = file.deletingLastPathComponent()
        guard folder.resolvingSymlinksInPath().path == copies.resolvingSymlinksInPath().path else { return }
        try? Self.files.removeItem(at: file)
        if Self.names(in: folder).isEmpty { try? Self.files.removeItem(at: folder) }
    }

    /// Makes the oldest file ready for the home. False if there is none.
    func next() throws -> Bool {
        guard let lot = Self.names(in: waiting).min() else { return false }
        let tried = trying.appending(path: lot)
        let ready = trying.appending(path: "\(lot)-piece")
        defer { for folder in [tried, ready] { try? Self.files.removeItem(at: folder) } }
        try saving {
            try Self.files.createDirectory(at: ready, withIntermediateDirectories: true)
            try Self.files.moveItem(at: waiting.appending(path: lot), to: tried)
        }
        guard let name = Self.names(in: tried).first else { throw Refusal.unknown }
        let file = tried.appending(path: name)
        if Self.isModel(file) {
            try saving { try Self.files.moveItem(at: file, to: ready.appending(path: "\(name).glb")) }
        } else {
            let (picture, ending) = try autoreleasepool { try Self.picture(file) }
            try saving { try picture.write(to: ready.appending(path: "\(name).\(ending)")) }
        }
        try saving {
            try Self.files.createDirectory(at: home.inbox, withIntermediateDirectories: true)
            try Self.files.moveItem(at: ready, to: home.inbox.appending(path: ready.lastPathComponent))
        }
        return true
    }

    /// Has the open home say that a file cannot be read.
    func complain() {
        let lot = home.inbox.appending(path: "\(number())-piece")
        try? Self.files.createDirectory(at: lot, withIntermediateDirectories: true)
        try? Data().write(to: lot.appending(path: "1.unknown"))
    }

    /// The time, but never the same one twice.
    private func number() -> String {
        last = max(last + 1, Int(Date.now.timeIntervalSince1970 * 1000))
        return "\(last)"
    }

    private func saving(_ work: () throws -> Void) throws {
        do { try work() } catch { throw Refusal.notSaved }
    }

    private static func names(in folder: URL) -> [String] { (try? files.contentsOfDirectory(atPath: folder.path)) ?? [] }

    /// What the other app calls it, without anything that could lead out of the folder.
    private static func plain(_ name: String) -> String {
        let kept = (name as NSString).deletingPathExtension.precomposedStringWithCanonicalMapping
            .map { $0.isLetter || $0.isNumber || " _-".contains($0) ? $0 : " " }
        let clean = String(String(kept).trimmingCharacters(in: .whitespaces).prefix(60))
        return clean.isEmpty ? "1" : clean
    }

    /// A binary glTF 2 that is all there.
    private static func isModel(_ file: URL) -> Bool {
        guard let handle = try? FileHandle(forReadingFrom: file) else { return false }
        defer { try? handle.close() }
        guard let head = try? handle.read(upToCount: 12), head.count == 12, head.prefix(4) == Data("glTF".utf8),
              let size = try? handle.seekToEnd() else { return false }
        func number(_ at: Int) -> UInt64 { head[at..<at + 4].reversed().reduce(0) { $0 << 8 + UInt64($1) } }
        return number(4) == 2 && number(8) <= size
    }

    /// Upright, not too large, and without the place where it was taken.
    private static func picture(_ file: URL) throws -> (Data, String) {
        guard let data = try? Data(contentsOf: file, options: .mappedIfSafe), Picture.isWhole(data),
              let source = CGImageSourceCreateWithData(data as CFData, nil), CGImageSourceGetCount(source) > 0 else { throw Refusal.unknown }
        let index = CGImageSourceGetPrimaryImageIndex(source)
        guard CGImageSourceGetStatusAtIndex(source, index) == .statusComplete,
              let about = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any],
              let width = about[kCGImagePropertyPixelWidth] as? Int, let height = about[kCGImagePropertyPixelHeight] as? Int,
              width > 0, height > 0 else { throw Refusal.unknown }
        guard width.multipliedReportingOverflow(by: height).overflow == false, width * height <= mostPixels else { throw Refusal.tooLarge }
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                        kCGImageSourceThumbnailMaxPixelSize: min(largest, max(width, height))]
        let isClear = about[kCGImagePropertyHasAlpha] as? Bool ?? false
        guard let small = CGImageSourceCreateThumbnailAtIndex(source, index, options as CFDictionary),
              let canvas = CGContext(data: nil, width: small.width, height: small.height, bitsPerComponent: 8, bytesPerRow: 0,
                                     space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                     bitmapInfo: (isClear ? CGImageAlphaInfo.premultipliedLast : .noneSkipLast).rawValue) else { throw Refusal.unknown }
        canvas.draw(small, in: CGRect(x: 0, y: 0, width: small.width, height: small.height))
        guard let image = canvas.makeImage(), let bare = Picture.bare(image, isClear: isClear) else { throw Refusal.unknown }
        return (bare, isClear ? "png" : "jpg")
    }
}
