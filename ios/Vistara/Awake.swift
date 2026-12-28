import UIKit

/// The iPhone does not lock itself while at least one part of the app needs it awake.
@MainActor
enum Awake {
    private static var reasons: Set<String> = []

    static func keep(_ reason: String, _ needed: Bool) {
        if needed { reasons.insert(reason) } else { reasons.remove(reason) }
        UIApplication.shared.isIdleTimerDisabled = !reasons.isEmpty
    }
}
