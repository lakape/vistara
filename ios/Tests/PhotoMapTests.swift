import simd
import XCTest
@testable import Vistara

final class PhotoMapTests: XCTestCase {
    func testAWalkAroundTheRoomLeavesNothingOut() {
        XCTAssertEqual(PhotoMap(Self.walk()).gaps, [])
        XCTAssertEqual(PhotoMap(Self.walk().map { .init(place: $0.place, ahead: -$0.ahead, tilt: 0, half: $0.half) }).gaps, [], "looking across the room")
    }

    func testASideWithoutPhotosIsFound() throws {
        let map = PhotoMap(Self.walk { !(0.3...2.6).contains($0) })
        XCTAssertEqual(map.gaps.count, 1)
        // Right of the start.
        let middle = try XCTUnwrap(map.gaps.first).reduce(.zero, +) / Double(map.gaps[0].count) - map.center
        XCTAssertGreaterThan(middle.x, 1.5)
        XCTAssertLessThan(abs(middle.y), 1)
    }

    /// Both walls are in the photos, but not where they meet.
    func testACornerWithoutPhotosIsFound() throws {
        let map = PhotoMap(Self.walk { !(0.1...1.5).contains($0) })
        XCTAssertEqual(map.gaps.count, 1)
        let middle = try XCTUnwrap(map.gaps.first).reduce(.zero, +) / Double(map.gaps[0].count) - map.center
        XCTAssertGreaterThan(middle.x, 0.5)
        XCTAssertLessThan(middle.y, -0.5)
    }

    func testPhotosOfTheFloorShowNoSide() {
        let map = PhotoMap(Self.walk().map { .init(place: $0.place, ahead: $0.ahead, tilt: -1, half: $0.half) })
        XCTAssertEqual(map.gaps.count, 1, "all around")
        XCTAssertEqual(simd_distance(map.gaps[0].first!, map.gaps[0].last!), 0, accuracy: 0.001)
        XCTAssertEqual(PhotoMap([]).gaps, [])
    }

    /// An upright iPhone sees less from left to right than one on its side, though both store the same kind of photo.
    func testAPhotoOnItsSideIsAsWideAsItWasHeld() {
        let upright = PhotoMap.View(Self.frame(1, x: 1, z: 2, heading: .pi / 2, tilt: 0.3))
        XCTAssertEqual(upright.heading, .pi / 2, accuracy: 0.001)
        XCTAssertEqual(upright.tilt, 0.3, accuracy: 0.001)
        XCTAssertEqual(upright.half, atan(720.0 / 1450), accuracy: 0.001)
        XCTAssertEqual(upright.place, [1, 2])
        var lying = Self.frame(1, x: 0, z: 0, heading: 0)
        lying.rotation = [0, 0, 0, 1]
        XCTAssertEqual(PhotoMap.View(lying).half, atan(960.0 / 1450), accuracy: 0.001)
        XCTAssertEqual(PhotoMap.View(lying).ahead, [0, -1])
    }

    func testEveryRoomHasItsOwnMap() {
        let frames = Self.frames(Self.walk()) + Self.frames(Self.walk(around: [6, 0]) { $0 < 3 }, from: Self.walk().count + 1)
        let scan = Scan(id: "x", frames: frames)
        // A room that was ended without a photo leaves its start behind.
        let start = frames[Self.walk().count].photo
        XCTAssertEqual(scan.photoMaps([frames[0].photo, start, start]).map(\.gaps.count), [0, 1])
        XCTAssertEqual(scan.photoMaps([]).count, 1)
    }

    // MARK: Invented walks

    /// Along the walls of a room of about 4.4 by 3.8 metres, clockwise and looking at them. `keeps` gets the direction.
    static func walk(around center: SIMD2<Double> = .zero, _ keeps: (Double) -> Bool = { _ in true }) -> [PhotoMap.View] {
        var views: [PhotoMap.View] = []
        func add(_ place: SIMD2<Double>, _ heading: Double) {
            guard keeps(heading) else { return }
            views.append(.init(place: center + place, ahead: [sin(heading), -cos(heading)], tilt: 0, half: atan(720.0 / 1450)))
        }
        let corners: [SIMD2<Double>] = [[-1.5, -1.2], [1.5, -1.2], [1.5, 1.2], [-1.5, 1.2]]
        for side in 0..<4 {
            let (from, to) = (corners[side], corners[(side + 1) % 4])
            for step in 0..<10 { add(from + (to - from) * Double(step) / 10, Double(side) * .pi / 2) }
            for step in 0..<6 { add(to, (Double(side) + Double(step) / 6) * .pi / 2) }
        }
        return views
    }

    static func frames(_ views: [PhotoMap.View], from first: Int = 1) -> [Scan.Frame] {
        views.enumerated().map { frame(first + $0, x: $1.place.x, z: $1.place.y, heading: $1.heading) }
    }

    private static func frame(_ number: Int, x: Double, z: Double, heading: Double, tilt: Double = 0) -> Scan.Frame {
        var frame = PhotoScanTests.frame(number: number)
        let held = simd_quatd(angle: -.pi / 2, axis: [0, 0, 1])
        frame.position = [x, 1.5, z]
        frame.rotation = (simd_quatd(angle: -heading, axis: [0, 1, 0]) * simd_quatd(angle: tilt, axis: [1, 0, 0]) * held).vector
        return frame
    }
}
