import CoreImage
import ImageIO
import simd
import UniformTypeIdentifiers

/// Decides when the camera has moved enough and is still enough for a sharp photo.
struct PhotoPicker {
    static let distance: Float = 0.3
    static let angle: Float = 15 * .pi / 180

    private var taken: simd_float4x4?
    private var before: (pose: simd_float4x4, time: TimeInterval)?
    /// The next photo is due, but it would be blurred.
    private(set) var isTooFast = false

    /// Call with every frame. `spacing` above 1 takes fewer photos, below 1 more.
    mutating func wants(_ pose: simd_float4x4, time: TimeInterval, exposure: TimeInterval, focal: Float, spacing: Float = 1) -> Bool {
        defer { before = (pose, time) }
        isTooFast = false
        guard let before, time > before.time else { return false }
        let due = taken.map { max(Self.shift($0, pose) / Self.distance, Self.turn($0, pose) / Self.angle) / spacing } ?? 1
        guard due >= 1 else { return false }
        // Pixels the picture smears during the exposure, for something 1.5 m away. A late photo may be a little less sharp.
        let speed = (Self.turn(before.pose, pose) + Self.shift(before.pose, pose) / 1.5) / Float(time - before.time)
        isTooFast = speed * Float(exposure) * focal > min(3 * due, 9)
        return !isTooFast
    }

    /// Call when the photo is really being saved.
    mutating func took(_ pose: simd_float4x4) { taken = pose }

    private static func shift(_ a: simd_float4x4, _ b: simd_float4x4) -> Float { simd_distance(a.columns.3, b.columns.3) }
    private static func turn(_ a: simd_float4x4, _ b: simd_float4x4) -> Float {
        let dot = abs(simd_dot(simd_quatf(a).normalized.vector, simd_quatf(b).normalized.vector))
        return 2 * acos(min(1, dot))
    }
}

enum Picture {
    private static let context = CIContext(options: [.cacheIntermediates: false])

    /// sRGB, without Exif, colour profile or any other metadata.
    static func jpeg(_ pixels: CVPixelBuffer) -> Data? {
        let quality = CIImageRepresentationOption(rawValue: kCGImageDestinationLossyCompressionQuality as String)
        return context.jpegRepresentation(of: CIImage(cvPixelBuffer: pixels), colorSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
                                          options: [quality: 0.9]).flatMap(withoutMetadata)
    }

    /// Drops every application and comment segment except the plain JFIF header.
    static func withoutMetadata(_ jpeg: Data) -> Data? {
        let bytes = [UInt8](jpeg)
        guard bytes.starts(with: [0xFF, 0xD8]) else { return nil }
        var clean = Data(bytes[0..<2])
        var at = 2
        while at + 4 <= bytes.count, bytes[at] == 0xFF {
            let marker = bytes[at + 1]
            let end = at + 2 + Int(bytes[at + 2]) << 8 + Int(bytes[at + 3])
            guard end <= bytes.count else { return nil }
            // The picture itself follows the start of scan.
            if marker == 0xDA { return clean + bytes[at...] }
            if !(0xE1...0xEF).contains(marker), marker != 0xFE { clean += bytes[at..<end] }
            at = end
        }
        return nil
    }

    /// Metres to 16 bit grey in millimetres. Points the sensor itself does not trust become 0, unknown.
    static func depth(_ metres: CVPixelBuffer, confidence: CVPixelBuffer?) -> Data? {
        CVPixelBufferLockBaseAddress(metres, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(metres, .readOnly) }
        if let confidence { CVPixelBufferLockBaseAddress(confidence, .readOnly) }
        defer { if let confidence { CVPixelBufferUnlockBaseAddress(confidence, .readOnly) } }
        guard let base = CVPixelBufferGetBaseAddress(metres) else { return nil }
        let (width, height) = (CVPixelBufferGetWidth(metres), CVPixelBufferGetHeight(metres))
        var grey = [UInt16](repeating: 0, count: width * height)
        for y in 0..<height {
            let row = base.advanced(by: y * CVPixelBufferGetBytesPerRow(metres)).assumingMemoryBound(to: Float32.self)
            let trust = confidence.flatMap { map in
                CVPixelBufferGetBaseAddress(map)?.advanced(by: y * CVPixelBufferGetBytesPerRow(map)).assumingMemoryBound(to: UInt8.self)
            }
            for x in 0..<width where row[x].isFinite && row[x] > 0 && trust?[x] != 0 {
                grey[y * width + x] = UInt16(min(row[x] * 1000, 65535).rounded())
            }
        }
        return png(grey, width: width, height: height)
    }

    /// Metres to what is in the middle of the picture. Nil or 0 if unknown.
    static func middle(_ metres: CVPixelBuffer) -> Float? {
        CVPixelBufferLockBaseAddress(metres, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(metres, .readOnly) }
        guard let base = CVPixelBufferGetBaseAddress(metres) else { return nil }
        let row = base.advanced(by: CVPixelBufferGetHeight(metres) / 2 * CVPixelBufferGetBytesPerRow(metres)).assumingMemoryBound(to: Float32.self)
        let found = row[CVPixelBufferGetWidth(metres) / 2]
        return found.isFinite ? found : nil
    }

    /// A photo from the library as JPEG. It keeps what the camera wrote into it, which helps to find out where it was taken.
    static func imported(_ data: Data) -> Data? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil), CGImageSourceGetCount(source) > 0 else { return nil }
        if CGImageSourceGetType(source) as String? == UTType.jpeg.identifier {
            return CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete ? data : nil
        }
        let jpeg = NSMutableData()
        guard let target = CGImageDestinationCreateWithData(jpeg, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        let index = CGImageSourceGetPrimaryImageIndex(source)
        let known = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any] ?? [:]
        var options: [CFString: Any] = [kCGImageDestinationLossyCompressionQuality: 0.9, kCGImageDestinationImageMaxPixelSize: 4096]
        // Not all of it survives a change of the format by itself, for example the focal length.
        for key in [kCGImagePropertyExifDictionary, kCGImagePropertyTIFFDictionary, kCGImagePropertyGPSDictionary, kCGImagePropertyOrientation] {
            options[key] = known[key]
        }
        if var exif = known[kCGImagePropertyExifDictionary] as? [CFString: Any] {
            // The size may change.
            exif[kCGImagePropertyExifPixelXDimension] = nil
            exif[kCGImagePropertyExifPixelYDimension] = nil
            options[kCGImagePropertyExifDictionary] = exif
        }
        CGImageDestinationAddImageFromSource(target, source, index, options as CFDictionary)
        return CGImageDestinationFinalize(target) ? jpeg as Data : nil
    }

    /// A small copy, the right way up if the photo says how it was held.
    static func thumbnail(_ url: URL, size: Int) -> CGImage? {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                        kCGImageSourceThumbnailMaxPixelSize: size]
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
    }

    static func png(_ grey: [UInt16], width: Int, height: Int) -> Data? {
        let data = NSMutableData()
        guard let provider = CGDataProvider(data: grey.withUnsafeBytes { Data($0) } as CFData),
              let image = CGImage(width: width, height: height, bitsPerComponent: 16, bitsPerPixel: 16, bytesPerRow: width * 2,
                                  space: CGColorSpaceCreateDeviceGray(), bitmapInfo: [.byteOrder16Little],
                                  provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent),
              let target = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(target, image, nil)
        return CGImageDestinationFinalize(target) ? onlyPixels(data as Data) : nil
    }

    /// False if the end of the file is missing. ImageIO reads such a picture all the same and makes the rest grey.
    static func isWhole(_ file: Data) -> Bool {
        func number(_ at: Int, _ count: Int) -> Int { file[at..<at + count].reduce(0) { $0 << 8 + Int($1) } }
        guard file.count > 12 else { return false }
        if file.starts(with: [0xFF, 0xD8]) {
            var at = 2
            // A small picture in the metadata has an end of its own, so this looks behind the start of scan.
            while at + 4 <= file.count, file[at] == 0xFF, file[at + 1] != 0xDA { at += 2 + number(at + 2, 2) }
            return at < file.count && file.range(of: Data([0xFF, 0xD9]), in: at..<file.count) != nil
        }
        if file.starts(with: [0x89, 0x50, 0x4E, 0x47]) { return file.range(of: Data("IEND".utf8), options: .backwards) != nil }
        if file.starts(with: Data("RIFF".utf8)) { return file[4..<8].reversed().reduce(0) { $0 << 8 + Int($1) } + 8 <= file.count }
        guard file[4..<8] == Data("ftyp".utf8) else { return true }
        // HEIC is a row of boxes, and each one says how long it is.
        var at = 0
        while at + 8 <= file.count {
            let size = number(at, 4)
            // The last one may go to the end, and a very large one has its size behind its name.
            if size == 0 { return true }
            guard size != 1 || at + 16 <= file.count else { return false }
            let next = size == 1 ? number(at + 9, 7) : size
            guard next >= 8 else { return false }
            at += next
        }
        return at == file.count
    }

    /// As JPEG, or as PNG if parts of it are clear. Only the pixels.
    static func bare(_ image: CGImage, isClear: Bool) -> Data? {
        let data = NSMutableData()
        let type = isClear ? UTType.png : .jpeg
        guard let target = CGImageDestinationCreateWithData(data, type.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(target, image, [kCGImageDestinationLossyCompressionQuality: 0.92] as CFDictionary)
        guard CGImageDestinationFinalize(target) else { return nil }
        return isClear ? onlyPixels(data as Data) : withoutMetadata(data as Data)
    }

    /// ImageIO adds an Exif chunk to every PNG. Only the header, the pixels and the end stay.
    private static func onlyPixels(_ png: Data) -> Data {
        var clean = png.prefix(8)
        var at = 8
        while at + 12 <= png.count {
            let end = at + 12 + png[at..<at + 4].reduce(0) { $0 << 8 + Int($1) }
            guard end <= png.count else { break }
            if [Data("IHDR".utf8), Data("IDAT".utf8), Data("IEND".utf8)].contains(png[at + 4..<at + 8]) { clean += png[at..<end] }
            at = end
        }
        return clean
    }
}
