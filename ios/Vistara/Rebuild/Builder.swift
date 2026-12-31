import os
import SwiftUI

/// Builds scans in 3D while the rest of the app goes on, one at a time.
@MainActor @Observable
final class Builder {
    static let shared = Builder()

    /// What the page of a scan shows.
    enum State: Equatable {
        case idle
        /// The share that is done, and whether the iPhone goes slower because it is warm or short of memory.
        case running(Double, isSlow: Bool)
        /// Another scan is being built.
        case busy
        /// The raw value is the key of its text.
        case failed(Problem)
    }
    enum Problem: String { case broken = "build.failed", memory = "build.failed.memory", space = "build.failed.space" }

    private var running: (id: String, share: Double, isSlow: Bool)?
    private var problem: (id: String, problem: Problem)?
    /// Goes up with every result, so that a page looks for it.
    private(set) var finished = 0
    @ObservationIgnored private var brake = Brake()

    init() {}
    /// As it is in the middle of a calculation.
    init(_ folder: ScanFolder, share: Double, isSlow: Bool = false) { running = (folder.id, share, isSlow) }

    func state(of folder: ScanFolder) -> State {
        if let running { return running.id == folder.id ? .running(running.share, isSlow: running.isSlow) : .busy }
        if let problem, problem.id == folder.id { return .failed(problem.problem) }
        return .idle
    }

    /// Without a detail, the free memory decides.
    @discardableResult
    func start(_ folder: ScanFolder, _ detail: Rebuild.Detail? = nil) -> Task<Void, Never>? {
        guard running == nil else { return nil }
        guard ScanFolder.freeSpace > 200_000_000 else {
            problem = (folder.id, .space)
            return nil
        }
        (problem, running, brake) = (nil, (folder.id, 0, false), Brake(isWaiting: brake.isWaiting))
        Awake.keep("build", true)
        // In the background iOS gives a little time, and after that the calculation rests until the app is back.
        var time = UIBackgroundTaskIdentifier.invalid
        func endTime() {
            UIApplication.shared.endBackgroundTask(time)
            time = .invalid
        }
        time = UIApplication.shared.beginBackgroundTask { endTime() }
        let brake = brake
        return Task {
            let result = await Task.detached(priority: .userInitiated) { Self.build(folder, detail ?? brake.detail, brake) { share, isSlow in
                Task { @MainActor in if self.brake === brake, self.running != nil { self.running = (folder.id, share, isSlow) } }
            } }.value
            running = nil
            problem = result.map { (folder.id, $0) }
            finished += 1
            Awake.keep("build", false)
            endTime()
        }
    }

    func stop() { brake.stop() }
    /// The camera and the home need the iPhone for themselves.
    func wait(_ isWaiting: Bool) { brake.isWaiting = isWaiting }
    /// The scan is being deleted.
    func forget(_ folder: ScanFolder) { if running?.id == folder.id { stop() } }

    /// Nil if it worked or was stopped.
    nonisolated private static func build(_ folder: ScanFolder, _ detail: Rebuild.Detail, _ brake: Brake, _ show: @escaping (Double, Bool) -> Void) -> Problem? {
        let start = Date.now
        var last = -1.0
        let work = Work(cores: brake.cores) { share in
            guard share - last > 0.005 else { return }
            last = share
            show(share, brake.isSlow)
        }
        do {
            let isDone = try folder.build(detail, work) { made, photos in
                BuildReport(seconds: -start.timeIntervalSinceNow, megabytes: brake.most / 1_000_000, heat: brake.heat, photos: photos,
                            triangles: made.parts.reduce(0) { $0 + $1.count / 3 })
            }
            return isDone ? nil : .broken
        } catch Work.Stop.cancelled { return nil } catch Work.Stop.memory { return .memory } catch { return .broken }
    }
}

/// Decides how much of the iPhone a calculation may use right now, and notes what it needed. Every thread may ask.
final class Brake: @unchecked Sendable {
    private let lock = NSLock()
    private var isStopped = false
    private var waits: Bool
    private var warned = Date.distantPast
    private var slow = false
    private var warmest = BuildReport.Heat.nominal
    private var bytes = 0
    private var observer: (any NSObjectProtocol)?

    init(isWaiting: Bool = false) {
        waits = isWaiting
        observer = NotificationCenter.default.addObserver(forName: UIApplication.didReceiveMemoryWarningNotification, object: nil, queue: nil) { [weak self] _ in
            self?.lock.withLock { self?.warned = .now }
        }
    }

    deinit { if let observer { NotificationCenter.default.removeObserver(observer) } }

    func stop() { lock.withLock { isStopped = true } }
    var isWaiting: Bool {
        get { lock.withLock { waits } }
        set { lock.withLock { waits = newValue } }
    }
    var isSlow: Bool { lock.withLock { slow } }
    var heat: BuildReport.Heat { lock.withLock { warmest } }
    /// The most memory the app has used, in bytes.
    var most: Int { lock.withLock { bytes } }

    /// What iOS still gives the app before it ends it. Nil where nobody knows, as in the simulator.
    private static var left: Int? {
        let left = os_proc_available_memory()
        return left > 0 ? Int(left) : nil
    }
    var detail: Rebuild.Detail { (Self.left ?? .max) > 1_300_000_000 ? .full : .small }

    /// For `Work`.
    func cores() throws -> Int {
        let (heat, used, left) = (BuildReport.Heat(ProcessInfo.processInfo.thermalState), Self.used, Self.left ?? .max)
        return try lock.withLock {
            if isStopped { throw Work.Stop.cancelled }
            if left < 120_000_000 { throw Work.Stop.memory }
            bytes = max(bytes, used)
            if heat.rawValue > warmest.rawValue { warmest = heat }
            let isShort = left < 400_000_000 || warned.timeIntervalSinceNow > -10
            slow = isShort || heat.rawValue >= BuildReport.Heat.serious.rawValue
            if waits || heat == .critical { return 0 }
            let all = ProcessInfo.processInfo.activeProcessorCount
            return isShort ? 1 : heat == .serious ? 2 : heat == .fair ? max(2, all / 2) : max(2, all - 1)
        }
    }

    /// Memory as iOS counts it.
    private static var used: Int {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) }
        }
        return result == KERN_SUCCESS ? Int(info.phys_footprint) : 0
    }
}

extension BuildReport.Heat {
    init(_ state: ProcessInfo.ThermalState) {
        switch state {
        case .nominal: self = .nominal
        case .fair: self = .fair
        case .serious: self = .serious
        default: self = .critical
        }
    }
}

// MARK: Screen

/// Lets somebody build a scan in 3D and says how it went the last time.
struct BuildPanel: View {
    let folder: ScanFolder
    let report: BuildReport?
    let state: Builder.State
    let start: () -> Void
    let stop: () -> Void
    let delete: () -> Void

    @EnvironmentObject private var settings: Settings

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            switch state {
            case .running(let share, let isSlow):
                Text(settings.text("build.running", ["percent": "\(Int(share * 100))"])).font(.headline).monospacedDigit()
                ProgressView(value: share).accessibilityHidden(true)
                note(isSlow ? "build.slow" : "build.open")
                BigButton(settings.text("build.stop"), prominent: false, action: stop)
            case .busy:
                note("build.busy")
            case .idle, .failed:
                if case .failed(let problem) = state { Text(settings.text(problem.rawValue)) }
                if let report {
                    Text(details(report)).font(.footnote).foregroundStyle(.secondary)
                    Button(settings.text("build.delete"), action: delete).frame(minHeight: 44).buttonStyle(.borderless)
                } else {
                    BigButton(settings.text("build.start"), action: start)
                    note("build.hint")
                }
            }
        }
        .padding(.vertical, 4)
    }

    private func note(_ key: String) -> some View { Text(settings.text(key)).font(.subheadline).foregroundStyle(.secondary) }

    private func details(_ report: BuildReport) -> String {
        let time = Duration.seconds(report.seconds.rounded()).formatted(.time(pattern: .minuteSecond))
        return settings.text("build.details", ["time": time, "memory": "\(report.megabytes)", "heat": settings.text("build.heat.\(report.heat)"), "photos": "\(report.photos)"])
    }
}
