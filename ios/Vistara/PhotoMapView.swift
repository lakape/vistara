import SwiftUI
import simd

extension Color {
    /// Not in the photos yet. Dark enough on white and bright enough on black.
    static let missing = Color(UIColor { $0.userInterfaceStyle == .dark ? UIColor(red: 1, green: 0.62, blue: 0.1, alpha: 1) : UIColor(red: 0.82, green: 0.31, blue: 0, alpha: 1) })
}

/// Draws where photos were taken, where they look and what is missing. No walls, because nobody knows them.
private struct PhotoMapDrawing: View, Equatable {
    let maps: [PhotoMap]
    /// The middle of the drawing, and how many metres have to fit into it.
    let center: SIMD2<Double>
    let extent: SIMD2<Double>
    /// An arrow in place of the last photo.
    var showsArrow = false
    var dot = 2.5

    /// Metres. How far a photo really shows something nobody knows either.
    static let sight = 1.2

    var body: some View {
        Canvas { context, size in
            let scale = min(size.width / extent.x, size.height / extent.y)
            func at(_ p: SIMD2<Double>) -> CGPoint {
                CGPoint(x: size.width / 2 + (p.x - center.x) * scale, y: size.height / 2 + (p.y - center.y) * scale)
            }
            let views = maps.flatMap(\.views)
            // All of them in one layer, so that they do not get darker where they overlap.
            var faint = context
            faint.opacity = 0.45
            faint.drawLayer { layer in
                for view in views where abs(view.tilt) < PhotoMap.View.steep {
                    let middle = Angle(radians: atan2(view.ahead.y, view.ahead.x))
                    layer.fill(Path { path in
                        path.move(to: at(view.place))
                        path.addArc(center: at(view.place), radius: Self.sight * scale, startAngle: middle - .radians(view.half),
                                    endAngle: middle + .radians(view.half), clockwise: false)
                    }, with: .color(.vistara))
                }
            }
            for map in maps {
                context.stroke(Path { $0.addLines(map.views.map { at($0.place) }) }, with: .color(.vistara.opacity(0.6)), lineWidth: dot * 0.6)
                for gap in map.gaps {
                    context.stroke(Path { $0.addLines(gap.map(at)) }, with: .color(.missing),
                                   style: StrokeStyle(lineWidth: dot * 2.8, lineCap: .round, lineJoin: .round))
                }
            }
            for view in showsArrow ? views.dropLast() : views[...] {
                let place = at(view.place)
                context.fill(Path(ellipseIn: CGRect(x: place.x - dot, y: place.y - dot, width: 2 * dot, height: 2 * dot)), with: .color(.vistara))
            }
            if showsArrow, let last = views.last {
                context.translateBy(x: at(last.place).x, y: at(last.place).y)
                context.rotate(by: .radians(last.heading))
                let arrow = Path { $0.addLines([[0, -11], [8, 9], [0, 4], [-8, 9]].map { CGPoint(x: $0[0], y: $0[1]) }); $0.closeSubpath() }
                context.stroke(arrow, with: .color(Color(.systemBackground)), lineWidth: 4)
                context.fill(arrow, with: .color(.primary))
            }
        }
    }
}

/// The room that is being scanned. It turns with the iPhone: what is on the left of the map is on the left of the user.
struct LivePhotoMap: View {
    let map: PhotoMap

    static let size = 148.0

    @EnvironmentObject private var settings: Settings
    @Environment(\.accessibilityReduceMotion) private var isCalm
    /// Goes on beyond a full turn, so that the map never spins back.
    @State private var turn = 0.0

    /// Where the last photo looked that was not too steep to tell.
    private var heading: Double { map.views.last { abs($0.tilt) < 70 * .pi / 180 }?.heading ?? 0 }

    var body: some View {
        let places = map.views.map { simd_distance($0.place, map.center) + PhotoMapDrawing.sight }
        let extent = 2 * ((places + map.gaps.joined().map { simd_distance($0, map.center) + 0.4 }).max() ?? 2)
        PhotoMapDrawing(maps: [map], center: map.center, extent: [extent, extent], showsArrow: true, dot: 2)
            .equatable()
            .rotationEffect(.radians(-turn))
            .frame(width: Self.size, height: Self.size)
            // Whatever the camera shows, the map has to stay readable.
            .background(Color(.systemBackground))
            .clipShape(.circle)
            .overlay { Circle().strokeBorder(.primary, lineWidth: 2) }
            .onChange(of: heading, initial: true) { _, heading in
                let next = turn + remainder(heading - turn, 2 * .pi)
                withAnimation(isCalm || map.views.count < 2 ? nil : .easeOut(duration: 0.3)) { turn = next }
            }
            .accessibilityElement()
            .accessibilityLabel(settings.text("scan.map"))
            .accessibilityValue(map.gaps.isEmpty ? "" : settings.text("scan.map.open"))
    }
}

/// All rooms of a scan, and one sentence that says what the map means.
struct PhotoMapCard: View {
    let maps: [PhotoMap]

    @EnvironmentObject private var settings: Settings

    var body: some View {
        let isMissing = maps.contains { !$0.gaps.isEmpty }
        let sight = PhotoMapDrawing.sight
        let places = maps.flatMap(\.views).map(\.place)
        let points = places.flatMap { [$0 - sight, $0 + sight] } + maps.flatMap(\.gaps).joined()
        let (low, high) = (points.reduce(points[0], simd_min), points.reduce(points[0], simd_max))
        VStack(alignment: .leading, spacing: 16) {
            PhotoMapDrawing(maps: maps, center: (low + high) / 2, extent: simd_max(high - low + 0.4, [4, 4]))
                .frame(height: 300)
                .background(Color(.secondarySystemBackground), in: .rect(cornerRadius: 16))
                .accessibilityElement()
                .accessibilityLabel(settings.text("scan.map"))
            Label {
                Text(settings.text(isMissing ? "scan.map.missing" : "scan.map.complete"))
            } icon: {
                Image(systemName: isMissing ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                    .foregroundStyle(isMissing ? Color.missing : .green)
            }.font(.title3)
        }
    }
}
