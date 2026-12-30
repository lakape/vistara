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
    }
}
