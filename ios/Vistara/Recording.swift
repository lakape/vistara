import ARKit
import SwiftUI

/// How this iPhone scans a room.
enum Way {
    /// RoomPlan finds the rooms, LiDAR the surface.
    case rooms
    /// Only photos and where each one was taken. The Studio builds the rooms from them.
    case photos

    @MainActor static var best: Way? {
        if Recorder.isSupported { return .rooms }
        return ARWorldTrackingConfiguration.isSupported ? .photos : nil
    }
}

/// Everything the screen of a scan shows.
struct ScanState: Equatable {
    enum Stage { case scanning, processing, roomDone, saving, finished }
    /// Why a scan slows down or ended on its own. The raw value is the key of its text.
    enum Notice: String {
        case warm = "scan.warm"
        case hot = "scan.ended.hot"
        case full = "scan.ended.full"
        case broken = "scan.ended.broken"
        case lost = "scan.room.lost"
    }

    /// So many photos are enough for a room.
    static let enoughPhotos = 60

    var way: Way
    var stage = Stage.scanning
    var notice: Notice?
    var hint: Hint?
    var photos = 0
    /// Those of the room that is being scanned.
    var roomPhotos = 0
    /// Of the room that is being scanned. Only for photos without LiDAR.
    var map = PhotoMap([])
    var roomCount = 0
    /// The scan ended on its own, and the user has to read why.
    var hasEnded: Bool { stage == .finished && [.hot, .full, .broken].contains(notice) }
}

/// Records rooms one after another in one ARSession, so that all of them share the same coordinates. Photos go to disk at once.
/// The two ways to scan, `Recorder` and `PhotoRecorder`, add the rest.
@MainActor @Observable
class Recording: NSObject {
    static let leastSpace: Int64 = 1_000_000_000

    var state: ScanState
    /// Set once the stage is finished, nil if there was nothing to save.
    private(set) var saved: ScanFolder?

    @ObservationIgnored let session: ARSession
    @ObservationIgnored let folder: ScanFolder
    @ObservationIgnored private let disk = DispatchQueue(label: "app.vistara.scan.disk", qos: .userInitiated)
    @ObservationIgnored private var picker = PhotoPicker()
    @ObservationIgnored private var coach: Coach
    @ObservationIgnored private var line = HintLine()
    @ObservationIgnored private var writing = false
    @ObservationIgnored private var roomStarts: [String] = []
    @ObservationIgnored private var lastTime: TimeInterval = 0
    @ObservationIgnored private var lastCheck = Date.now
    @ObservationIgnored private var lastDraft = Date.now
    @ObservationIgnored private var clock: Task<Void, Never>?

    init(_ way: Way, session: ARSession, folder: ScanFolder) {
        (self.session, self.folder) = (session, folder)
        state = ScanState(way: way)
        coach = Coach(needsSteps: way == .photos)
        super.init()
        clock = Task { [weak self] in
            while !Task.isCancelled {
                self?.tick()
                try? await Task.sleep(for: .milliseconds(33))
            }
        }
    }

    // MARK: What the two ways do in their own way

    /// The picture of the camera.
    var camera: UIView { UIView() }
    /// Starts the camera for a room.
    func run() {}
    /// Ends the room, and calls `roomEnded` when it is ready.
    func closeRoom() { roomEnded(found: state.roomPhotos > 0) }
    /// Ends the camera.
    func stop() { session.pause() }
    /// Writes what is known besides the photos. Runs on another thread.
    func draft() -> @Sendable (ScanFolder) -> Void { { _ in } }
    /// Above 1 takes fewer photos, below 1 more.
    var spacing: Float { state.notice == .warm ? 2 : 1 }
    var advice: Hint? { nil }
    /// So little was captured that the room can hardly be done.
    var isAlmostEmpty: Bool { state.roomPhotos < 15 }

    // MARK: Steps

    func startRoom() {
        state.notice = nil
        state.roomPhotos = 0
        if state.way == .photos {
            state.map = PhotoMap([])
            roomStarts.append(Self.photo(state.photos + 1))
            let (starts, folder) = (roomStarts, folder)
            disk.async { try? folder.save(roomStarts: starts) }
        }
        coach.startRoom()
        enter(.scanning)
        run()
    }

    func endRoom() {
        guard state.stage == .scanning else { return }
        enter(.processing)
        closeRoom()
    }

    func roomEnded(found: Bool) {
        if found { state.roomCount += 1 } else { state.notice = .lost }
        enter(.roomDone)
        saveDraft()
    }

    /// Hints belong to what was going on before.
    func enter(_ stage: ScanState.Stage) {
        line = HintLine()
        state.hint = nil
        state.stage = stage
    }

    /// Saves everything recorded so far, also in the middle of a room.
    func finish(_ reason: ScanState.Notice? = nil) async {
        guard state.stage != .saving, state.stage != .finished else { return }
        if let reason { state.notice = reason }
        enter(.saving)
        // Keeps the app alive for the last files when it was sent to the background.
        let time = UIApplication.shared.beginBackgroundTask()
        defer { UIApplication.shared.endBackgroundTask(time) }
        let (write, folder) = (draft(), folder)
        close()
        let result = await onDisk { () -> Scan? in
            write(folder)
            return try? folder.finish()
        }
        if result != nil { saved = folder }
        state.stage = .finished
    }

    func discard() async {
        enter(.finished)
        close()
        let folder = folder
        await onDisk { try? folder.delete() }
    }

    private func close() {
        clock?.cancel()
        stop()
    }

    /// Behind every write that is already waiting.
    private func onDisk<T>(_ work: @escaping () -> T) async -> T {
        await withCheckedContinuation { next in disk.async { next.resume(returning: work()) } }
    }

    private func saveDraft() {
        lastDraft = .now
        let (write, folder) = (draft(), folder)
        disk.async { write(folder) }
    }

    // MARK: Photos and hints

    private func tick() {
        guard state.stage == .scanning || state.stage == .roomDone else { return }
        if lastCheck.timeIntervalSinceNow < -1 { checkPhone() }
        guard let frame = session.currentFrame, frame.timestamp > lastTime else { return }
        lastTime = frame.timestamp
        if state.stage == .scanning { takePhoto(frame) }
        showHint(frame)
    }

    private func showHint(_ frame: ARFrame) {
        let look = Coach.Look(tracking: .init(frame.camera.trackingState), brightness: frame.lightEstimate.map { Double($0.ambientIntensity) },
                              isTooFast: picker.isTooFast, distance: frame.sceneDepth.flatMap { Picture.middle($0.depthMap) }, advice: advice)
        let wanted = state.stage == .scanning ? coach.hint(look, at: frame.timestamp) : coach.trouble(look, at: frame.timestamp)
        let shown = line.show(wanted, at: frame.timestamp)
        if shown != state.hint { state.hint = shown }
    }

    private func takePhoto(_ frame: ARFrame) {
        let camera = frame.camera
        guard case .normal = camera.trackingState else { return }
        guard picker.wants(camera.transform, time: frame.timestamp, exposure: camera.exposureDuration,
                           focal: camera.intrinsics[0][0], spacing: spacing), !writing else { return }
        picker.took(camera.transform)
        // One at a time: a frame holds a camera buffer that ARKit needs back.
        writing = true
        let (number, folder) = (state.photos + 1, folder)
        disk.async { [weak self] in
            let saved = autoreleasepool { Self.save(frame, number: number, in: folder) }
            let (pose, time) = (frame.camera.transform, frame.timestamp)
            Task { @MainActor in self?.wrote(saved, pose, time) }
        }
    }

    private func wrote(_ saved: Scan.Frame?, _ pose: simd_float4x4, _ time: TimeInterval) {
        writing = false
        guard let saved else { return }
        state.photos += 1
        state.roomPhotos += 1
        if state.way == .photos { state.map = PhotoMap(state.map.views + [PhotoMap.View(saved)]) }
        coach.took(pose, at: time)
    }

    nonisolated private static func photo(_ number: Int) -> String { String(format: "photos/%04d.jpg", number) }

    /// Nil if it could not be saved.
    nonisolated private static func save(_ frame: ARFrame, number: Int, in folder: ScanFolder) -> Scan.Frame? {
        let (pixels, camera) = (frame.capturedImage, frame.camera)
        let map = frame.sceneDepth ?? frame.smoothedSceneDepth
        let depth = map.flatMap { Picture.depth($0.depthMap, confidence: $0.confidenceMap) }
        guard let photo = Picture.jpeg(pixels) else { return nil }
        let name = String(format: "%04d", number)
        // The photo is stored as the sensor sees it. ARKit measures its camera in the same view: X right, Y up, looking along -Z.
        let entry = Scan.Frame(
            photo: Self.photo(number), depth: depth == nil ? nil : "depth/\(name).png", pose: camera.transform,
            width: CVPixelBufferGetWidth(pixels), height: CVPixelBufferGetHeight(pixels), intrinsics: camera.intrinsics,
            exposure: camera.exposureDuration,
            iso: (frame.exifData["ISOSpeedRatings"] as? [NSNumber])?.first?.doubleValue,
            kelvin: frame.lightEstimate.map { Double($0.ambientColorTemperature) })
        return entry.isValid && (try? folder.add(entry, photo: photo, depth: depth)) != nil ? entry : nil
    }

    private func checkPhone() {
        lastCheck = .now
        let heat = ProcessInfo.processInfo.thermalState
        if heat == .critical { return end(.hot) }
        if ScanFolder.freeSpace < Self.leastSpace / 2 { return end(.full) }
        if heat == .serious { state.notice = .warm } else if state.notice == .warm { state.notice = nil }
        if lastDraft.timeIntervalSinceNow < (heat == .serious ? -120 : -30) { saveDraft() }
    }

    func end(_ reason: ScanState.Notice) { Task { await finish(reason) } }
}

extension Scan.Frame {
    /// The camera as ARKit describes it.
    init(photo: String, depth: String?, pose: simd_float4x4, width: Int, height: Int, intrinsics: simd_float3x3,
         exposure: Double?, iso: Double?, kelvin: Double?) {
        let place = pose.columns.3
        self.init(photo: photo, depth: depth, position: rounded(SIMD3(place.x, place.y, place.z)), rotation: turn(of: pose),
                  width: width, height: height, focal: SIMD2(rounded(intrinsics[0][0]), rounded(intrinsics[1][1])),
                  center: SIMD2(rounded(intrinsics[2][0]), rounded(intrinsics[2][1])), exposure: exposure, iso: iso, kelvin: kelvin)
    }
}
