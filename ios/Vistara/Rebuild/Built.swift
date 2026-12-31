import Foundation
import ImageIO
import UniformTypeIdentifiers

/// How the last calculation went on this iPhone.
struct BuildReport: Codable, Equatable {
    enum Heat: Int, Codable { case nominal, fair, serious, critical }

    static let currentFormat = 1
    var format = BuildReport.currentFormat
    var seconds: Double
    /// The most memory the app used meanwhile, in megabytes.
    var megabytes: Int
    /// The warmest it got.
    var heat: Heat
    var photos: Int
    var triangles: Int
}

/// The rooms as they really look. A cache beside the scan: only this iPhone needs it, and it can be built again at any time.
struct Built {
    var surface: Painted
    var report: BuildReport
    /// The picture of each part of the surface.
    var pictures: [URL]
}

extension ScanFolder {
    private var report: URL { cache.appending(path: "report.json") }
    private static func surface(in folder: URL) -> URL { folder.appending(path: "surface.bin") }
    private static func picture(_ number: Int, in folder: URL) -> URL { folder.appending(path: "\(number).jpg") }

    func readBuilt() -> Built? {
        guard let report = try? JSONDecoder().decode(BuildReport.self, from: Data(contentsOf: report)), report.format == BuildReport.currentFormat,
              let surface = (try? Data(contentsOf: Self.surface(in: cache), options: .mappedIfSafe)).flatMap(Painted.init(data:)) else { return nil }
        let pictures = surface.parts.indices.map { Self.picture($0, in: cache) }
        return pictures.allSatisfy { FileManager.default.fileExists(atPath: $0.path) } ? Built(surface: surface, report: report, pictures: pictures) : nil
    }

    func deleteBuilt() { try? FileManager.default.removeItem(at: cache) }

    /// Builds the rooms and keeps them. Everything is written somewhere else first, so the scan never sees a half result.
    /// `report` is asked at the end. False if the scan shows nothing.
    func build(_ detail: Rebuild.Detail = .full, _ work: Work, report: (Painted, Int) -> BuildReport) throws -> Bool {
        let (scan, files) = (try read(), FileManager.default)
        let part = URL.temporaryDirectory.appending(path: "\(UUID().uuidString).rebuild")
        try files.createDirectory(at: part, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: part) }
        let mesh = readMesh()
        let build = Rebuild(frames: scan.frames, surface: Shape(vertices: mesh?.vertices ?? [], triangles: mesh?.faces ?? []), detail: detail) { frame in
            frame.depth.flatMap { Picture.grey(url.appending(path: $0)) }
        } photo: { frame, width in
            Picture.pixels(url.appending(path: frame.photo), size: width)
        }
        guard let made = try build.run(work, save: { number, pixels in
            guard Picture.write(pixels, to: Self.picture(number, in: part)) else { throw CocoaError(.fileWriteUnknown) }
        }) else { return false }
        try made.data.write(to: Self.surface(in: part))
        try JSONEncoder().encode(report(made, scan.frames.count)).write(to: part.appending(path: "report.json"))
        // The user may have deleted the scan or stopped at the last moment.
        try work.check()
        guard (try? read()) != nil else { throw Work.Stop.cancelled }
        deleteBuilt()
        try files.moveItem(at: part, to: cache)
        return true
    }
}

extension Scan {
    /// A scan with LiDAR and photos.
    var canBuild: Bool { !frames.isEmpty && (hasMesh || frames.contains { $0.depth != nil }) }
}

// MARK: Files

extension Painted {
    /// Counts first: vertices, parts, corners of each part. Then the vertices, their places in the pictures and the corners, all little endian.
    var data: Data {
        var data = Data()
        func append<T>(_ values: [T]) { values.withUnsafeBytes { data.append(contentsOf: $0) } }
        append([UInt32(vertices.count), UInt32(parts.count)] + parts.map { UInt32($0.count) })
        append(vertices.flatMap { [$0.x, $0.y, $0.z] })
        append(spots.flatMap { [$0.x, $0.y] })
        for part in parts { append(part) }
        return data
    }

    /// Nil for anything but what `data` writes.
    init?(data: Data) {
        var at = 0
        func take<T>(_ count: Int, _ zero: T) -> [T]? {
            let size = count * MemoryLayout<T>.stride
            guard count >= 0, count <= data.count, at + size <= data.count else { return nil }
            var values = [T](repeating: zero, count: count)
            values.withUnsafeMutableBytes { _ = data.copyBytes(to: $0, from: data.startIndex + at..<data.startIndex + at + size) }
            at += size
            return values
        }
        guard let head = take(2, UInt32(0)), head[1] < 64, let sizes = take(Int(head[1]), UInt32(0)),
              let places = take(Int(head[0]) * 3, Float(0)), let spots = take(Int(head[0]) * 2, Float(0)) else { return nil }
        vertices = (0..<Int(head[0])).map { [places[$0 * 3], places[$0 * 3 + 1], places[$0 * 3 + 2]] }
        self.spots = (0..<Int(head[0])).map { [spots[$0 * 2], spots[$0 * 2 + 1]] }
        for size in sizes {
            guard size % 3 == 0, let part = take(Int(size), UInt32(0)), part.allSatisfy({ $0 < head[0] }) else { return nil }
            parts.append(part)
        }
        guard at == data.count, places.allSatisfy(\.isFinite), spots.allSatisfy(\.isFinite) else { return nil }
    }
}

extension Picture {
    /// A depth picture as `depth` writes it.
    static func grey(_ url: URL) -> DepthPicture? {
        guard let image = open(url).flatMap({ CGImageSourceCreateImageAtIndex($0, 0, nil) }), image.bitsPerComponent == 16, image.bitsPerPixel == 16,
              let data = image.dataProvider?.data as Data?, data.count >= image.bytesPerRow * (image.height - 1) + image.width * 2 else { return nil }
        let isLittle = image.bitmapInfo.contains(.byteOrder16Little)
        let (width, height, row) = (image.width, image.height, image.bytesPerRow)
        let values = Store<UInt16>(0, count: width * height)
        data.withUnsafeBytes { bytes in
            for y in 0..<height {
                for x in 0..<width {
                    let value = bytes.loadUnaligned(fromByteOffset: y * row + x * 2, as: UInt16.self)
                    values[y * width + x] = isLittle ? UInt16(littleEndian: value) : UInt16(bigEndian: value)
                }
            }
        }
        return DepthPicture(width: width, height: height, values: values)
    }

    /// A photo as the sensor saw it, at most `size` pixels wide.
    static func pixels(_ url: URL, size: Int?) -> Pixels? {
        guard let source = open(url) else { return nil }
        let image: CGImage?
        if let size {
            let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: size, kCGImageSourceShouldCache: false]
            image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
        } else { image = CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCache: false] as CFDictionary) }
        guard let image, image.width > 1, image.height > 1 else { return nil }
        let values = Store(SIMD4<UInt8>.zero, count: image.width * image.height)
        guard let context = CGContext(data: values.at, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: image.width * 4,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return Pixels(width: image.width, height: image.height, values: values)
    }

    /// As JPEG. The pixels are not copied, because there are many.
    static func write(_ pixels: Pixels, to url: URL) -> Bool {
        let bytes = pixels.width * pixels.height * 4
        guard let provider = CGDataProvider(dataInfo: nil, data: pixels.values.at, size: bytes, releaseData: { _, _, _ in }),
              let image = CGImage(width: pixels.width, height: pixels.height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: pixels.width * 4,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipLast.rawValue),
                                  provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent),
              let target = CGImageDestinationCreateWithURL(url as CFURL, UTType.jpeg.identifier as CFString, 1, nil) else { return false }
        CGImageDestinationAddImage(target, image, [kCGImageDestinationLossyCompressionQuality: 0.85] as CFDictionary)
        return withExtendedLifetime(pixels) { CGImageDestinationFinalize(target) }
    }

    private static func open(_ url: URL) -> CGImageSource? { CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary) }
}
