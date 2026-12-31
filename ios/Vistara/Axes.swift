import SceneKit
import UIKit

/// Which way the home lies in the picture, the same as unity/Assets/App/Axes.cs: x to the right on the plan, y up on the plan, z to the ceiling.
struct Axis {
    let letter: String
    /// In the scan, where up is y.
    let way: simd_float3
    let color: SIMD3<Double>

    static let all = [
        Axis(letter: "X", way: [1, 0, 0], color: [0.94, 0.27, 0.33]),
        Axis(letter: "Y", way: [0, 0, -1], color: [0.52, 0.78, 0.1]),
        Axis(letter: "Z", way: [0, 1, 0], color: [0.24, 0.56, 0.96]),
    ]

    /// One end of an axis in the picture. The middle is zero, y goes down as on the screen, and what is nearer has more depth.
    struct End {
        let axis: Axis
        let isFront: Bool
        let at: SIMD2<Double>
        let depth: Float
        var way: simd_float3 { isFront ? axis.way : -axis.way }
    }

    /// All ends as a camera with this rotation sees them, the farthest first.
    static func ends(seenFrom eye: simd_quatf) -> [End] {
        all.flatMap { axis in
            [true, false].map { isFront in
                let at = eye.inverse.act(isFront ? axis.way : -axis.way)
                return End(axis: axis, isFront: isFront, at: [Double(at.x), Double(-at.y)], depth: at.z)
            }
        }.sorted { $0.depth < $1.depth }
    }

    /// How high the camera may stand, in degrees. Straight up or down it would not know which way to lie.
    static let heights: ClosedRange<Float> = -89...89

    /// From the middle of the home to the camera that looks from this side. From above, the home lies the way it does on a plan.
    static func camera(from way: simd_float3) -> simd_float3 {
        let flat: simd_float3 = way.y == 0 ? way : [0, 0, 1]
        return camera(heading: atan2(flat.x, flat.z), up: asin(way.y))
    }

    /// The same way after a drag in points, y down. The home follows the finger.
    static func turned(_ way: simd_float3, by drag: CGPoint) -> simd_float3 {
        let speed = 0.4 * Float.pi / 180
        return camera(heading: atan2(way.x, way.z) - Float(drag.x) * speed, up: asin(min(max(way.y, -1), 1)) + Float(drag.y) * speed)
    }

    private static func camera(heading: Float, up: Float) -> simd_float3 {
        let up = min(max(up, heights.lowerBound * .pi / 180), heights.upperBound * .pi / 180)
        return [sin(heading) * cos(up), sin(up), cos(heading) * cos(up)]
    }
}

/// The axes in a corner of a 3D view. They follow its camera, a tap on a ball looks from there, and a drag turns the view.
final class AxesView: UIView, SCNSceneRendererDelegate, UIGestureRecognizerDelegate {
    static let side: CGFloat = 88
    private static let ball: CGFloat = 9.5
    private static let reach = side / 2 - ball - 1
    /// A finger is less exact than a mouse.
    private static let touch: CGFloat = 20

    var eye = simd_quatf(ix: 0, iy: 0, iz: 0, r: 1) {
        didSet { if eye.vector != oldValue.vector { setNeedsDisplay() } }
    }
    /// Gets the side from which the home is to be seen.
    private let look: (simd_float3) -> Void
    /// Gets how far the finger went.
    private let turn: (CGPoint) -> Void
    private var isHeld = false {
        didSet { setNeedsDisplay() }
    }

    init(look: @escaping (simd_float3) -> Void, turn: @escaping (CGPoint) -> Void) {
        (self.look, self.turn) = (look, turn)
        super.init(frame: .zero)
        (isOpaque, contentMode) = (false, .redraw)
        isAccessibilityElement = true
        addGestureRecognizer(UITapGestureRecognizer(target: self, action: #selector(tap)))
        let drag = UIPanGestureRecognizer(target: self, action: #selector(dragged))
        (drag.maximumNumberOfTouches, drag.delegate) = (1, self)
        addGestureRecognizer(drag)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    /// Voice Over reads the sides as actions, because the balls move and cover each other.
    func describe(_ settings: Settings) {
        accessibilityLabel = settings.text("scan.axes")
        let sides: [(String, simd_float3)] = [("above", [0, 1, 0]), ("below", [0, -1, 0]), ("front", [0, 0, 1]), ("back", [0, 0, -1]), ("left", [-1, 0, 0]), ("right", [1, 0, 0])]
        accessibilityCustomActions = sides.map { side, way in
            UIAccessibilityCustomAction(name: settings.text("scan.axes.\(side)")) { [look] _ in
                look(way)
                return true
            }
        }
    }

    /// Also while the view turns on by itself after a swipe.
    nonisolated func renderer(_ renderer: any SCNSceneRenderer, didRenderScene scene: SCNScene, atTime time: TimeInterval) {
        guard let eye = renderer.pointOfView?.presentation.simdWorldOrientation else { return }
        DispatchQueue.main.async { self.eye = eye }
    }

    /// The corners beside the circle belong to the view below.
    override func point(inside point: CGPoint, with event: UIEvent?) -> Bool {
        hypot(point.x - bounds.midX, point.y - bounds.midY) <= Self.side / 2
    }

    /// The view below would turn along with a drag that begins here.
    func gestureRecognizer(_ drag: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool { other.view !== self }

    @objc private func dragged(_ drag: UIPanGestureRecognizer) {
        isHeld = drag.state == .began || drag.state == .changed
        turn(drag.translation(in: self))
        drag.setTranslation(.zero, in: self)
    }

    @objc private func tap(_ tap: UITapGestureRecognizer) {
        if let way = way(at: tap.location(in: self)) { look(way) }
    }

    /// The nearest ball to a finger. The one in front wins where two lie over each other.
    func way(at point: CGPoint) -> simd_float3? {
        func distance(_ end: Axis.End) -> CGFloat {
            let ball = place(end)
            return hypot(ball.x - point.x, ball.y - point.y)
        }
        let ends = Axis.ends(seenFrom: eye).reversed()
        let hit = ends.first { distance($0) <= Self.ball } ?? ends.min { distance($0) < distance($1) }
        return hit.flatMap { distance($0) <= Self.touch ? $0.way : nil }
    }

    private func place(_ end: Axis.End) -> CGPoint {
        CGPoint(x: bounds.midX + end.at.x * Self.reach, y: bounds.midY + end.at.y * Self.reach)
    }

    override func draw(_ rect: CGRect) {
        if isHeld {
            UIColor.label.withAlphaComponent(0.16).setFill()
            UIBezierPath(ovalIn: bounds).fill()
        }
        for end in Axis.ends(seenFrom: eye) {
            let at = place(end)
            // The other end is darker.
            let shade = end.isFront ? end.axis.color : end.axis.color * 0.45 + SIMD3(0.11, 0.118, 0.137) * 0.55
            let color = UIColor(red: shade.x, green: shade.y, blue: shade.z, alpha: 1)
            if end.isFront {
                let line = UIBezierPath()
                line.move(to: CGPoint(x: bounds.midX, y: bounds.midY))
                line.addLine(to: at)
                (line.lineWidth, line.lineCapStyle) = (2.5, .round)
                color.setStroke()
                line.stroke()
            }
            color.setFill()
            let radius = end.isFront ? Self.ball : Self.ball - 1.5
            UIBezierPath(ovalIn: CGRect(x: at.x - radius, y: at.y - radius, width: 2 * radius, height: 2 * radius)).fill()
            guard end.isFront else { continue }
            let letter = NSAttributedString(string: end.axis.letter, attributes: [
                .font: UIFont.systemFont(ofSize: 12, weight: .bold), .foregroundColor: UIColor(red: 0.05, green: 0.05, blue: 0.06, alpha: 1),
            ])
            let size = letter.size()
            letter.draw(at: CGPoint(x: at.x - size.width / 2, y: at.y - size.height / 2))
        }
    }
}
