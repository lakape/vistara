import SwiftUI

enum Language: String, CaseIterable {
    case en, de
    var name: String { self == .en ? "English" : "Deutsch" }
}

enum Units: String, CaseIterable { case metric, imperial }

final class Settings: ObservableObject {
    @AppStorage("language") var language = Language.en { willSet { objectWillChange.send() } }
    @AppStorage("units") var units = Units.metric { willSet { objectWillChange.send() } }
    /// Which way the home lies in the 3D view. `Workbench.cs` reads and writes the same entry.
    @AppStorage("axes") var showsAxes = true { willSet { objectWillChange.send() } }

    var locale: Locale { Locale(identifier: language.rawValue) }

    private static let texts = Dictionary(uniqueKeysWithValues: Language.allCases.map { language in
        let url = Bundle.main.url(forResource: language.rawValue, withExtension: "json")!
        return (language, try! JSONDecoder().decode([String: String].self, from: Data(contentsOf: url)))
    })

    /// A text from texts/en.json or texts/de.json, with its placeholders filled in.
    func text(_ key: String, _ values: [String: String] = [:]) -> String {
        guard let text = Self.texts[language]?[key] else {
            assertionFailure("no text for \(key)")
            return key
        }
        return values.reduce(text) { $0.replacingOccurrences(of: "{\($1.key)}", with: $1.value) }
    }

    func length(_ metres: Double) -> String { Length.show(metres, units, locale) }
}

/// The same output as `Length.Show` in core/src/Length.cs.
enum Length {
    private static let inch = 0.0254
    private static let mile = 5280 * 12 * inch

    static func show(_ metres: Double, _ units: Units, _ locale: Locale) -> String {
        let length = abs(metres)
        return (metres < 0 ? "-" : "") + (units == .metric ? metric(length, locale) : imperial(length, locale))
    }

    private static func number(_ value: Double, digits: Int, _ locale: Locale) -> String {
        value.formatted(.number.precision(.fractionLength(0...digits)).grouping(.never)
            .rounded(rule: .toNearestOrAwayFromZero).locale(locale))
    }

    private static func metric(_ m: Double, _ locale: Locale) -> String {
        if (m * 1000).rounded(.toNearestOrEven) < 1000 { return number(m * 100, digits: 1, locale) + " cm" }
        return m < 1000 ? number(m, digits: 3, locale) + " m" : number(m / 1000, digits: 2, locale) + " km"
    }

    private static func imperial(_ m: Double, _ locale: Locale) -> String {
        if m >= mile { return number(m / mile, digits: 2, locale) + " mi" }
        let eighths = Int((m / inch * 8).rounded())
        let (feet, inches, rest) = (eighths / 96, eighths % 96 / 8, eighths % 8)
        let fraction = rest == 0 ? "" : rest % 4 == 0 ? "1/2" : rest % 2 == 0 ? "\(rest / 2)/4" : "\(rest)/8"
        let inch = [inches == 0 && rest != 0 ? "" : "\(inches)", fraction].filter { !$0.isEmpty }.joined(separator: " ")
        if feet == 0 { return inch + " in" }
        return eighths % 96 == 0 ? "\(feet) ft" : "\(feet) ft \(inch) in"
    }
}
