import Foundation
import simd

/// What the photos of one room show, seen from above. Without LiDAR nobody knows where the walls are,
/// so this only knows where the camera was and where it looked.
struct PhotoMap: Equatable {
    /// One photo from above: X is to the right, Z is down.
    struct View: Equatable {
        var place: SIMD2<Double>
        /// Where the camera looked, 1 long.
        var ahead: SIMD2<Double>
        /// Radians above the horizon.
        var tilt: Double
        /// Radians from the middle of the photo to its left and right edge, the way the iPhone was held.
        var half: Double

        /// So steep, a photo shows mostly ceiling or floor.
        static let steep = 40 * Double.pi / 180

        func shows(_ point: SIMD2<Double>) -> Bool {
            let way = point - place
            let distance = simd_length(way)
            return abs(tilt) < Self.steep && (0.3...7).contains(distance) && simd_dot(way, ahead) >= cos(half) * distance
        }
    }

    private static let sectors = 48
    /// The walls are somewhat further out than the camera was.
    private static let margin = 1.0
    /// Somebody who stays in the middle still has a room around them.
    private static let least = 1.5

    let views: [View]
    /// Middle of the places.
    let center: SIMD2<Double>
    /// Lines around the places, along the sides that hardly any photo shows.
    let gaps: [[SIMD2<Double>]]

    /// Looks from the middle of the places in every direction, a little further than the camera ever was. Two photos have to show that
    /// spot, as one alone gives no depth. This also finds a corner that was left out between two walls that were photographed.
    init(_ views: [View]) {
        self.views = views
        guard let first = views.first?.place else {
            center = .zero
            gaps = []
            return
        }
        let middle = (views.reduce(first) { simd_min($0, $1.place) } + views.reduce(first) { simd_max($0, $1.place) }) / 2
        center = middle

        let step = 2 * Double.pi / Double(Self.sectors)
        func way(_ sector: Double) -> SIMD2<Double> { [cos(sector * step), sin(sector * step)] }
        let ways = (0..<Self.sectors).map { way(Double($0)) }
        let reach = ways.map { way in views.map { simd_dot($0.place - middle, way) }.max()! }
        /// Where the shape around all places ends in this direction, and the margin.
        func edge(_ sector: Double) -> SIMD2<Double> {
            let way = way(sector)
            let end = zip(ways, reach).compactMap { side, reach in
                let slope = simd_dot(side, way)
                return slope > 0.01 ? reach / slope : nil
            }.min()!
            return middle + way * max(end + Self.margin, Self.least)
        }

        let isSeen = (0..<Self.sectors).map { sector in
            let spot = edge(Double(sector))
            return views.lazy.filter { $0.shows(spot) }.prefix(2).count == 2
        }
        func line(_ sectors: ClosedRange<Int>) -> [SIMD2<Double>] {
            stride(from: Double(sectors.lowerBound) - 0.5, through: Double(sectors.upperBound) + 0.5, by: 0.25).map(edge)
        }
        guard let start = isSeen.firstIndex(of: true) else {
            gaps = [line(0...Self.sectors - 1)]
            return
        }
        var found: [ClosedRange<Int>] = []
        for sector in start..<start + Self.sectors where !isSeen[sector % Self.sectors] {
            if let last = found.last, last.upperBound == sector - 1 {
                found[found.count - 1] = last.lowerBound...sector
            } else {
                found.append(sector...sector)
            }
        }
        // A single one is less than the measure is good for.
        gaps = found.filter { $0.count > 1 }.map(line)
    }
}

extension PhotoMap.View {
    init(_ frame: Scan.Frame) {
        let turn = simd_quatd(vector: frame.rotation)
        let look = turn.act([0, 0, -1])
        // Straight up or down there is no direction, and such a photo does not count.
        let flat = SIMD2(look.x, look.z)
        let ahead = simd_length(flat) > 1e-6 ? simd_normalize(flat) : [0, -1]
        // Level and to the right, as the sensor sees it. An upright iPhone has its sensor on its side, so this is mostly Y.
        let level = turn.inverse.act([-ahead.y, 0, ahead.x])
        let (across, along) = (Double(frame.width) / 2 / frame.focal.x, Double(frame.height) / 2 / frame.focal.y)
        self.init(place: [frame.position.x, frame.position.z], ahead: ahead, tilt: asin(min(max(look.y, -1), 1)),
                  half: atan(min(across / max(abs(level.x), 1e-6), along / max(abs(level.y), 1e-6))))
    }

    /// Clockwise from above, 0 looks along negative Z.
    var heading: Double { atan2(ahead.x, -ahead.y) }
}

extension Scan {
    /// One map for each room. `starts` has the first photo of each room, and without it all of them are one.
    func photoMaps(_ starts: [String]) -> [PhotoMap] {
        Dictionary(grouping: frames) { frame in starts.filter { $0 <= frame.photo }.count }
            .sorted { $0.key < $1.key }
            .map { PhotoMap($0.value.map(PhotoMap.View.init)) }
    }
}
