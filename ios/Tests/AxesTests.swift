import simd
import XCTest
@testable import Vistara

final class AxesTests: XCTestCase {
    /// The same ends of the axes at the same places as in the Studio.
    func testAxesInThePicture() {
        func picture(from way: simd_float3) -> [String] {
            let place = Axis.camera(from: way)
            XCTAssertEqual(simd_length(place), 1, accuracy: 0.001)
            let side = simd_normalize(simd_cross([0, 1, 0], place))
            let eye = simd_quatf(simd_float3x3(side, simd_cross(place, side), place))
            func end(_ isThere: (Axis.End) -> Bool) -> String {
                Axis.ends(seenFrom: eye).filter(isThere).map { ($0.isFront ? "" : "-") + $0.axis.letter }.joined(separator: " ")
            }
            // To the right, up, and in front of everything.
            return [end { $0.at.x > 0.9 }, end { $0.at.y < -0.9 }, end { $0.depth > 0.9 }]
        }
        XCTAssertEqual(picture(from: [0, 1, 0]), ["X", "Y", "Z"], "above, like a plan")
        XCTAssertEqual(picture(from: [0, 0, 1]), ["X", "Z", "-Y"], "front")
        XCTAssertEqual(picture(from: [0, 0, -1]), ["-X", "Z", "Y"], "back")
        XCTAssertEqual(picture(from: [1, 0, 0]), ["Y", "Z", "X"], "right")
        XCTAssertEqual(picture(from: [-1, 0, 0]), ["-Y", "Z", "-X"], "left")
        XCTAssertEqual(picture(from: [0, -1, 0]), ["X", "-Y", "-Z"], "below")
    }

    /// The home follows the finger, and a drag ends straight above and straight below.
    func testDrag() {
        let front = Axis.camera(from: [0, 0, 1])
        XCTAssertLessThan(Axis.turned(front, by: CGPoint(x: 50, y: 0)).x, -0.3)
        XCTAssertGreaterThan(Axis.turned(front, by: CGPoint(x: 0, y: 50)).y, 0.3)
        XCTAssertGreaterThan(Axis.turned(front, by: CGPoint(x: 0, y: 5000)).y, 0.999)
        let below = Axis.turned(front, by: CGPoint(x: 0, y: -5000))
        XCTAssertLessThan(below.y, -0.999)
        XCTAssertEqual(simd_distance(Axis.turned(below, by: CGPoint(x: 0, y: 89 / 0.4)), front), 0, accuracy: 0.01)
    }
}
