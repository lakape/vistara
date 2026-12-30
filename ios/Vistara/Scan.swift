import Foundation
import simd

// The scan format of core/src/Scan.cs and core/src/Project.cs. Metres, right-handed, Y up.
// Vectors are SIMD values, which Codable writes as short arrays.

struct Scan: Codable, Equatable {
    static let currentFormat = 1

    var format = Scan.currentFormat
    var id: String
    var rooms: [Room] = []
    var furniture: [Furniture] = []
    var hasMesh = false
    var frames: [Frame] = []
    /// Ordinary photos, photos/<name>.jpg, and nobody knows yet where they were taken.
    var loose: [String]?

    /// Nothing to show in 3D yet. The Studio builds the rooms from the photos.
    var isPhotos: Bool { rooms.isEmpty && !hasMesh && !photos.isEmpty }
    var photos: [String] { frames.map(\.photo) + (loose ?? []) }

    struct Room: Codable, Equatable {
        var id: String
        var name: String
        /// Corners as x and z, in order around the room.
        var floor: [SIMD2<Double>]
        var level: Double
        var height: Double
        var walls: [Wall]
    }

    struct Wall: Codable, Equatable {
        var start: SIMD2<Double>
        var end: SIMD2<Double>
        var openings: [Opening] = []
        var length: Double { simd_distance(start, end) }
    }

    struct Opening: Codable, Equatable {
        enum Kind: String, Codable { case door, window, passage }
        enum Hinge: String, Codable { case none, start, end }
        var kind: Kind
        var offset: Double
        var sill: Double
        var width: Double
        var height: Double
        var hinge = Hinge.none
        var opensInward = false
    }

    struct Furniture: Codable, Equatable {
        var id: String
        var category: String
        var position: SIMD3<Double>
        var rotation: SIMD4<Double>
        var size: SIMD3<Double>
        var confidence: Double
    }

    struct Frame: Codable, Equatable {
        var photo: String
        var depth: String?
        var position: SIMD3<Double>
        var rotation: SIMD4<Double>
        var width: Int
        var height: Int
        var focal: SIMD2<Double>
        var center: SIMD2<Double>
        var exposure: Double?
        var iso: Double?
        var kelvin: Double?
    }

    enum ReadError: Error { case newerFormat }

    static func read(_ data: Data) throws -> Scan {
        struct Header: Decodable { var format: Int }
        guard try JSONDecoder().decode(Header.self, from: data).format <= currentFormat else { throw ReadError.newerFormat }
        return try JSONDecoder().decode(Scan.self, from: data)
    }

    func data() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        return try encoder.encode(self)
    }

    /// Without the parts core/src/Rules.cs refuses, so that one bad measurement never costs the whole scan.
    func valid() -> Scan {
        var scan = self
        var ids = Set<String>()
        var photos = Set<String>()
        scan.rooms = rooms.filter { $0.isValid && ids.insert($0.id).inserted }
        scan.furniture = furniture.filter { $0.isValid && ids.insert($0.id).inserted }
        scan.loose = loose?.filter { $0.wholeMatch(of: #/photos/[0-9a-z\-]{1,64}\.jpg/#) != nil && photos.insert($0).inserted }
        scan.frames = frames.filter { $0.isValid && photos.insert($0.photo).inserted }
        return scan
    }
}

private func finite(_ numbers: Double...) -> Bool { numbers.allSatisfy(\.isFinite) }
private func positive(_ numbers: Double...) -> Bool { numbers.allSatisfy { $0.isFinite && $0 > 0 } }
private func isUnit(_ q: SIMD4<Double>) -> Bool { abs(simd_length_squared(q) - 1) < 0.001 }

extension Scan.Room {
    var isValid: Bool {
        floor.count >= 3 && floor.allSatisfy { finite($0.x, $0.y) } && level.isFinite && positive(height)
            && walls.allSatisfy { wall in
                positive(wall.length) && wall.openings.allSatisfy {
                    positive($0.width, $0.height) && $0.offset >= 0 && $0.sill >= 0
                        && $0.offset + $0.width <= wall.length + 0.05 && $0.sill + $0.height <= height + 0.05
                }
            }
    }
}

extension Scan.Furniture {
    var isValid: Bool {
        finite(position.x, position.y, position.z) && isUnit(rotation) && positive(size.x, size.y, size.z)
            && (0...1).contains(confidence)
    }
}

extension Scan.Frame {
    var isValid: Bool {
        finite(position.x, position.y, position.z, center.x, center.y) && isUnit(rotation)
            && width > 0 && height > 0 && positive(focal.x, focal.y)
            && [exposure, iso, kelvin].allSatisfy { $0?.isFinite ?? true }
    }
}
