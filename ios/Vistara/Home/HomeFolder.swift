import Foundation

/// Where the part of the app that is made with Unity (`unity/Assets/Phone`) has its copy of the project and finds what this app hands it.
/// Not in Documents, because the Files app shows that.
struct HomeFolder {
    static let standard = HomeFolder(url: URL.applicationSupportDirectory.appending(path: "home"))

    let url: URL
    private var keys: URL { url.appending(path: "identity") }
    private var identity: URL { keys.appending(path: "identity.json") }
    /// `Follower.cs` reads it again and again.
    private var address: URL { url.appending(path: "studio.txt") }
    /// Each file for the home lies in a folder of its own there. `Inbox.cs` takes them.
    var inbox: URL { url.appending(path: "inbox") }
    private static let files = FileManager.default

    /// So many files have not been taken yet.
    var arrived: Int { ((try? Self.files.contentsOfDirectory(atPath: inbox.path)) ?? []).filter { $0.hasSuffix("-piece") }.count }

    /// A project of the Studio has been here before, so it opens without the Studio too.
    var hasProject: Bool {
        let projects = url.appending(path: "projects")
        return ((try? Self.files.contentsOfDirectory(atPath: projects.path)) ?? [])
            .contains { Self.files.fileExists(atPath: projects.appending(path: $0).appending(path: "sync.json").path) }
    }

    /// The same as in core/src/Sync/Identity.cs, which refuses a file with anything else in it.
    private struct Content: Codable {
        struct Device: Codable { var key, kind, since: String }
        var secret: String
        var paired: [Device]
    }

    private static let days: DateFormatter = {
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.timeZone = .gmt
        format.dateFormat = "yyyy-MM-dd"
        return format
    }()

    func prepare() throws {
        var folder = url
        try Self.files.createDirectory(at: folder, withIntermediateDirectories: true)
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try folder.setResourceValues(values)
    }

    /// The key only lies outside of the keychain while the home is open.
    func lend(_ me: Identity) throws {
        try prepare()
        try Self.files.createDirectory(at: keys, withIntermediateDirectories: true)
        try Self.files.setAttributes([.posixPermissions: 0o700, .protectionKey: FileProtectionType.completeUntilFirstUserAuthentication],
                                     ofItemAtPath: keys.path)
        let paired = me.paired.map { Content.Device(key: $0.key, kind: "studio", since: Self.days.string(from: $0.since)) }
        try JSONEncoder().encode(Content(secret: me.secret.hex, paired: paired))
            .write(to: identity, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        try Self.files.setAttributes([.posixPermissions: 0o600], ofItemAtPath: identity.path)
    }

    /// True while the home is open, and after the app was ended in the middle of that.
    var isLent: Bool { Self.files.fileExists(atPath: keys.path) }

    /// Deletes the key. Returns the Studios that were paired while the home was open.
    func takeBack(_ me: Identity?) throws -> [PairedStudio] {
        let content = (try? Data(contentsOf: identity)).flatMap { try? JSONDecoder().decode(Content.self, from: $0) }
        if isLent { try Self.files.removeItem(at: keys) }
        guard let me, let content, content.secret == me.secret.hex else { return [] }
        return content.paired.filter { $0.kind == "studio" && !me.knows($0.key) }
            .map { PairedStudio(key: $0.key, since: Self.days.date(from: $0.since) ?? .now) }
    }

    func write(address: String) throws {
        try Data(address.utf8).write(to: self.address, options: .atomic)
    }
}

/// Language and units, which `Texts.cs` keeps in the same place under names of its own.
extension Settings {
    private static let homeLanguages = [Language.en, .de], homeUnits = [Units.metric, .imperial]

    func lend(to defaults: UserDefaults = .standard) {
        defaults.set(Self.homeLanguages.firstIndex(of: language)!, forKey: "home.language")
        defaults.set(Self.homeUnits.firstIndex(of: units)!, forKey: "home.units")
    }

    func takeBack(from defaults: UserDefaults = .standard) {
        func chosen<T>(_ key: String, _ all: [T]) -> T? {
            (defaults.object(forKey: key) as? Int).flatMap { all.indices.contains($0) ? all[$0] : nil }
        }
        if let chosen = chosen("home.language", Self.homeLanguages), chosen != language { language = chosen }
        if let chosen = chosen("home.units", Self.homeUnits), chosen != units { units = chosen }
    }
}
