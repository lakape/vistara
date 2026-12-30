import ARKit
import simd

/// What the user should do now. The raw value is the key of its text.
enum Hint: String, CaseIterable {
    case start = "scan.hint.start"
    case walk = "scan.hint.walk"
    case sideways = "scan.hint.sideways"
    case slower = "scan.hint.slower"
    case light = "scan.hint.light"
    case closer = "scan.hint.closer"
    case away = "scan.hint.away"
    case plain = "scan.hint.plain"
    case ceiling = "scan.hint.ceiling"
    case back = "scan.hint.back"
}

/// Shows one hint at a time and long enough to read it.
struct HintLine {
    static let least: TimeInterval = 2
    /// A hint that is needed again within this time does not go away in between.
    static let pause: TimeInterval = 1

    private(set) var shown: Hint?
    private var since: TimeInterval = 0
    private var needed: TimeInterval = 0

    mutating func show(_ wanted: Hint?, at time: TimeInterval) -> Hint? {
        if wanted == shown {
            needed = time
        } else if shown == nil || time - since >= Self.least && (wanted != nil || time - needed >= Self.pause) {
            (shown, since, needed) = (wanted, time, time)
        }
        return shown
    }
}

/// Chooses the hint that helps most right now.
struct Coach {
    /// How well the iPhone knows where it is.
    enum Tracking { case good, starting, fast, plain, lost }

    /// What one picture of the camera says.
    struct Look {
        var tracking = Tracking.good
        /// 1000 is a well lit room.
        var brightness: Double?
        var isTooFast = false
        /// Metres to what is in the middle of the picture. Only LiDAR knows it.
        var distance: Float?
        /// What RoomPlan asks for.
        var advice: Hint?
    }

    /// Photos without depth say nothing about it if the camera only turned.
    let needsSteps: Bool

    private var wasGood: TimeInterval?
    private var fastSince: TimeInterval?
    private var places: [SIMD3<Float>] = []
    private var count = 0
    private var lastPhoto: TimeInterval?
    private var sawCeiling = false

    init(needsSteps: Bool) { self.needsSteps = needsSteps }

    mutating func startRoom() {
        var next = Coach(needsSteps: needsSteps)
        next.wasGood = wasGood
        self = next
    }

    mutating func took(_ pose: simd_float4x4, at time: TimeInterval) {
        (count, lastPhoto) = (count + 1, time)
        places = places.suffix(4) + [SIMD3(pose.columns.3.x, pose.columns.3.y, pose.columns.3.z)]
        // The camera looks along its negative Z axis. From 20 degrees up, half of a photo is above eye height.
        if -pose.columns.2.y > 0.34 { sawCeiling = true }
    }

    /// What is wrong with the picture itself, also on the way to the next room.
    mutating func trouble(_ look: Look, at time: TimeInterval) -> Hint? {
        let isDark = look.brightness.map { $0 < 100 } ?? false
        if look.tracking == .good {
            wasGood = time
            return isDark ? .light : nil
        }
        fastSince = nil
        // It does not come back by itself.
        if let wasGood, time - wasGood > 5 { return .back }
        return switch look.tracking {
        case .good: nil
        case .starting: .start
        case .fast: .slower
        case .plain: isDark ? .light : .plain
        case .lost: .back
        }
    }

    mutating func hint(_ look: Look, at time: TimeInterval) -> Hint? {
        if let trouble = trouble(look, at: time) { return trouble }
        fastSince = look.isTooFast ? fastSince ?? time : nil
        if let fastSince, time - fastSince > 0.7 { return .slower }
        if let advice = look.advice { return advice }
        if let distance = look.distance, distance > 0 {
            if distance < 0.4 { return .away }
            if distance > 4.5 { return .closer }
        }
        if needsSteps, places.count == 5, places.allSatisfy({ simd_distance($0, places[0]) < 0.25 }) { return .sideways }
        if count >= 25, !sawCeiling { return .ceiling }
        if count < 3 { return .walk }
        if let lastPhoto, time - lastPhoto > 8 { return .walk }
        return nil
    }
}

extension Coach.Tracking {
    init(_ state: ARCamera.TrackingState) {
        self = switch state {
        case .normal: .good
        case .notAvailable: .starting
        case .limited(.initializing): .starting
        case .limited(.excessiveMotion): .fast
        case .limited(.insufficientFeatures): .plain
        case .limited(.relocalizing): .lost
        case .limited: .plain
        }
    }
}
