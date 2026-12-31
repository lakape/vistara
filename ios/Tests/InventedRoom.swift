import Foundation
import simd
@testable import Vistara

/// A room made of boxes that knows what every camera would see in it. Its walls lie at x and z = 0 and at `size`.
struct InventedRoom {
    struct Box {
        var low, high: SIMD3<Float>
        /// As light, not as sRGB.
        var color: SIMD3<Float>
        /// Every second stripe of this width is darker.
        var stripe: Float = 0

        func light(_ p: SIMD3<Float>) -> SIMD3<Float> {
            stripe > 0 && Int(((p.x + p.y + p.z) / stripe).rounded(.down)) & 1 == 0 ? color * 0.6 : color
        }

        /// Below 0 inside.
        func distance(_ p: SIMD3<Float>) -> Float {
            let d = simd_max(low - p, p - high)
            return simd_length(simd_max(d, .zero)) + min(d.max(), 0)
        }
    }

    static let size: SIMD3<Float> = [3.2, 2.4, 2.8]
    static let red: SIMD3<Float> = [0.5, 0.12, 0.08], blue: SIMD3<Float> = [0.08, 0.16, 0.45], green: SIMD3<Float> = [0.12, 0.4, 0.14]
    static let wood: SIMD3<Float> = [0.35, 0.2, 0.1], white: SIMD3<Float> = [0.6, 0.58, 0.52]

    var boxes: [Box]

    init() {
        let (size, thick) = (Self.size, Float(0.3))
        boxes = [
            Box(low: [-thick, -thick, -thick], high: [size.x + thick, 0, size.z + thick], color: Self.wood, stripe: 0.4),
            Box(low: [-thick, size.y, -thick], high: [size.x + thick, size.y + thick, size.z + thick], color: Self.white),
            Box(low: [-thick, 0, -thick], high: [0, size.y, size.z + thick], color: Self.red),
            Box(low: [size.x, 0, -thick], high: [size.x + thick, size.y, size.z + thick], color: Self.white),
            Box(low: [0, 0, -thick], high: [size.x, size.y, 0], color: Self.white, stripe: 0.5),
            Box(low: [0, 0, size.z], high: [size.x, size.y, size.z + thick], color: Self.green),
            // A cupboard in a corner.
            Box(low: [2.5, 0, 0], high: [3.2, 1.3, 0.9], color: Self.blue),
        ]
    }

    func distance(_ p: SIMD3<Float>) -> Float { boxes.map { $0.distance(p) }.min()! }
    /// What is really there.
    func light(_ p: SIMD3<Float>) -> SIMD3<Float> { boxes.min { abs($0.distance(p)) < abs($1.distance(p)) }!.light(p) }

    /// Somebody turns in a small circle and looks a little up and down.
    func frames(_ turns: Int, width: Int, height: Int) -> [Scan.Frame] {
        (0..<turns * 3).map { i in
            let part: Double = Double(i % turns) + Double(i / turns) / 3
            let yaw: Double = part / Double(turns) * 2 * .pi
            let pitch = [-0.55, 0.0, 0.5][i / turns]
            let middle = SIMD3<Double>(1.4, 1.4, 1.6)
            let (a, b) = (SIMD4(0, sin(yaw / 2), 0, cos(yaw / 2)), SIMD4(sin(pitch / 2), 0, 0, cos(pitch / 2)))
            // First the pitch, then the yaw.
            let turn = SIMD4<Double>(a.w * b.x, a.y * b.w, -(a.y * b.x), a.w * b.w)
            let name = String(format: "%04d", i + 1)
            return Scan.Frame(photo: "photos/\(name).jpg", depth: "depth/\(name).png", position: middle + [sin(yaw) * 0.5, 0, cos(yaw) * 0.5], rotation: turn,
                              width: width, height: height, focal: [Double(width) * 0.72, Double(width) * 0.72], center: [Double(width) / 2, Double(height) / 2],
                              exposure: 0.01 * pow(2, sin(Double(i) * 1.7)), iso: 200, kelvin: nil)
        }
    }

    /// The nearest box along a ray, and how far in lengths of the ray.
    private func hit(_ from: SIMD3<Float>, _ ray: SIMD3<Float>) -> (box: Box, far: Float) {
        var best = (box: boxes[0], far: Float.infinity)
        for box in boxes {
            let (a, b) = ((box.low - from) / ray, (box.high - from) / ray)
            let (near, far) = (simd_min(a, b).max(), simd_max(a, b).min())
            if near <= far, near > 0, near < best.far { best = (box, near) }
        }
        return best
    }

    private func each(_ frame: Scan.Frame, _ width: Int, _ height: Int, _ body: (Int, Box, SIMD3<Float>, Float) -> Void) {
        let eye = Eye(frame)
        for i in 0..<width * height {
            let (u, v) = ((Float(i % width) + 0.5) / Float(width), (Float(i / width) + 0.5) / Float(height))
            let ray = eye.point(u, v, 1) - eye.place
            let (box, far) = hit(eye.place, ray)
            body(i, box, eye.place + ray * far, far)
        }
    }

    /// Millimetres, with the noise of a sensor.
    func depth(_ frame: Scan.Frame, _ width: Int, _ height: Int, noise: Float = 0.008) -> [UInt16] {
        var result = [UInt16](repeating: 0, count: width * height)
        each(frame, width, height) { i, _, _, far in
            let wave: Float = sinf(Float(i) * 12.9898 + Float(frame.position.x) * 78.233) * 43758.547
            let share: Float = wave - wave.rounded(.down) - 0.5
            result[i] = UInt16((far + share * 2 * noise) * 1000)
        }
        return result
    }

    /// sRGB, as bright as the exposure of the photo makes it.
    func photo(_ frame: Scan.Frame, _ width: Int, _ height: Int) -> [SIMD4<UInt8>] {
        var result = [SIMD4<UInt8>](repeating: .zero, count: width * height)
        let gain = Float((frame.exposure ?? 0.01) * (frame.iso ?? 200) / 2)
        each(frame, width, height) { i, box, place, _ in result[i] = SIMD4(Self.bytes(box.light(place) * gain), 255) }
        return result
    }

    static func bytes(_ light: SIMD3<Float>) -> SIMD3<UInt8> {
        var result = SIMD3<UInt8>()
        for k in 0..<3 {
            let c = max(0, min(1, light[k]))
            result[k] = UInt8((c <= 0.0031308 ? c * 12.92 : 1.055 * powf(c, 1 / 2.4) - 0.055) * 255 + 0.5)
        }
        return result
    }

    /// The inner sides of the room without the cupboard, in coarse triangles. The front looks into the room.
    static var walls: (vertices: [SIMD3<Float>], faces: [SIMD3<UInt32>]) {
        var (vertices, faces) = ([SIMD3<Float>](), [SIMD3<UInt32>]())
        for axis in 0..<3 {
            let (u, v) = ((axis + 1) % 3, (axis + 2) % 3)
            for isHigh in [false, true] {
                let count = 8
                for i in 0..<count * count {
                    let first = UInt32(vertices.count)
                    for (a, b) in [(0, 0), (1, 0), (1, 1), (0, 1)] {
                        var p = SIMD3<Float>.zero
                        p[axis] = isHigh ? size[axis] : 0
                        p[u] = size[u] * Float(i % count + a) / Float(count)
                        p[v] = size[v] * Float(i / count + b) / Float(count)
                        vertices.append(p)
                    }
                    faces += isHigh ? [[first, first + 2, first + 1], [first, first + 3, first + 2]] : [[first, first + 1, first + 2], [first, first + 2, first + 3]]
                }
            }
        }
        return (vertices, faces)
    }
}
