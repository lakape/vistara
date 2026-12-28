import ARKit
import RoomPlan
import SwiftUI

/// Records rooms one after another in one ARSession, so that all of them share the same coordinates.
/// RoomPlan finds the rooms, ARKit the surface, and photos with depth go to disk at once.
@MainActor @Observable
final class Recorder: NSObject, RoomCaptureViewDelegate, RoomCaptureSessionDelegate {
    enum Stage { case scanning, processing, roomDone, saving, finished }
    /// Why a scan slows down or ended on its own. The raw value is the key of its text.
    enum Notice: String {
        case warm = "scan.warm"
        case hot = "scan.ended.hot"
        case full = "scan.ended.full"
        case lost = "scan.room.lost"
    }

    static var isSupported: Bool {
        RoomCaptureSession.isSupported && ARWorldTrackingConfiguration.supportsSceneReconstruction(.meshWithClassification)
    }
    static let leastSpace: Int64 = 1_000_000_000

    private(set) var stage = Stage.scanning
    private(set) var notice: Notice?
    private(set) var photos = 0
    private(set) var roomCount = 0
    /// Set once the stage is finished, nil if there was nothing to save.
    private(set) var saved: ScanFolder?
    /// The scan ended on its own, and the user has to read why.
    var hasEnded: Bool { stage == .finished && (notice == .hot || notice == .full) }

    @ObservationIgnored let view: RoomCaptureView
    @ObservationIgnored private let session = ARSession()
    @ObservationIgnored private let folder: ScanFolder
    @ObservationIgnored private let disk = DispatchQueue(label: "app.vistara.scan.disk", qos: .userInitiated)
    @ObservationIgnored private let roomName: (CapturedRoom, Int) -> String

    @ObservationIgnored private var done: [CapturedRoom] = []
    /// The room being scanned, as RoomPlan sees it so far.
    @ObservationIgnored private var live: CapturedRoom?
    /// The surface of finished rooms. ARKit may drop it when the next room starts.
    @ObservationIgnored private var surface: [UUID: ARMeshAnchor] = [:]
    @ObservationIgnored private var picker = PhotoPicker()
    @ObservationIgnored private var writing = false
    @ObservationIgnored private var lastTime: TimeInterval = 0
    @ObservationIgnored private var lastCheck = Date.now
    @ObservationIgnored private var lastDraft = Date.now
    @ObservationIgnored private var clock: Task<Void, Never>?

    init(roomName: @escaping (CapturedRoom, Int) -> String) throws {
        self.roomName = roomName
        folder = try ScanFolder.create()
        view = RoomCaptureView(frame: .zero, arSession: session)
        super.init()
        view.delegate = self
        view.captureSession.delegate = self
        clock = Task { [weak self] in
            while !Task.isCancelled {
                self?.tick()
                try? await Task.sleep(for: .milliseconds(33))
            }
        }
    }

    // RoomCaptureViewDelegate asks for NSCoding. A recording is never archived.
    nonisolated required init?(coder: NSCoder) { nil }
    nonisolated func encode(with coder: NSCoder) {}

    // MARK: Steps

    func startRoom() {
        live = nil
        notice = nil
        stage = .scanning
        view.captureSession.run(configuration: .init())
    }

    func endRoom() {
        guard stage == .scanning else { return }
        stage = .processing
        keepSurface()
        view.captureSession.stop(pauseARSession: false)
        awaitRoom()
    }

    /// Saves everything recorded so far, also in the middle of a room.
    func finish(_ reason: Notice? = nil) async {
        guard stage != .saving, stage != .finished else { return }
        if let reason { notice = reason }
        keepSurface()
        stage = .saving
        // Keeps the app alive for the last files when it was sent to the background.
        let time = UIApplication.shared.beginBackgroundTask()
        defer { UIApplication.shared.endBackgroundTask(time) }
        close()
        let (scan, surface, folder) = (draft(), Array(surface.values), folder)
        let result = await onDisk { () -> Scan? in
            try? folder.save(Mesh(surface))
            try? folder.save(draft: scan)
            return try? folder.finish()
        }
        if result != nil { saved = folder }
        stage = .finished
    }

    func discard() async {
        stage = .finished
        close()
        let folder = folder
        await onDisk { try? folder.delete() }
    }

    private func close() {
        clock?.cancel()
        view.captureSession.stop(pauseARSession: true)
        session.pause()
    }

    /// Behind every write that is already waiting.
    private func onDisk<T>(_ work: @escaping () -> T) async -> T {
        await withCheckedContinuation { next in disk.async { next.resume(returning: work()) } }
    }

    // MARK: Rooms

    private func awaitRoom() {
        let count = done.count
        Task {
            try? await Task.sleep(for: .seconds(40))
            if stage == .processing, done.count == count { add(nil) }
        }
    }

    private func add(_ room: CapturedRoom?) {
        guard stage == .processing else { return }
        // The live room stands in if the final pass found less than was already there.
        let best = [room, live].compactMap { $0 }.first { Scan.Room($0, name: "") != nil }
        if let best { done.append(best) }
        notice = best == nil ? .lost : notice
        live = nil
        roomCount = done.count
        stage = .roomDone
        saveDraft()
    }

    private func draft() -> Scan {
        let rooms = done + [live].compactMap { $0 }
        return Scan(id: folder.id,
                    rooms: rooms.enumerated().compactMap { Scan.Room($1, name: roomName($1, $0 + 1)) },
                    furniture: rooms.flatMap { $0.objects.map(Scan.Furniture.init) })
    }

    private func keepSurface() {
        for case let anchor as ARMeshAnchor in session.currentFrame?.anchors ?? [] { surface[anchor.identifier] = anchor }
    }

    private func saveDraft() {
        lastDraft = .now
        keepSurface()
        let (scan, surface, folder) = (draft(), Array(surface.values), folder)
        disk.async {
            try? folder.save(draft: scan)
            try? folder.save(Mesh(surface))
        }
    }

    // MARK: Photos

    private func tick() {
        guard stage == .scanning else { return }
        if lastCheck.timeIntervalSinceNow < -1 { checkPhone() }
        guard let frame = session.currentFrame, frame.timestamp > lastTime else { return }
        lastTime = frame.timestamp
        let camera = frame.camera
        guard case .normal = camera.trackingState else { return }
        let spacing: Float = notice == .warm ? 2 : 1
        guard picker.wants(camera.transform, time: frame.timestamp, exposure: camera.exposureDuration,
                           focal: camera.intrinsics[0][0], spacing: spacing), !writing else { return }
        picker.took(camera.transform)
        // One at a time: a frame holds a camera buffer that ARKit needs back.
        writing = true
        let (number, folder) = (photos + 1, folder)
        disk.async { [weak self] in
            let saved = autoreleasepool { Self.save(frame, number: number, in: folder) }
            Task { @MainActor in
                self?.writing = false
                if saved { self?.photos = number }
            }
        }
    }

    nonisolated private static func save(_ frame: ARFrame, number: Int, in folder: ScanFolder) -> Bool {
        let (pixels, camera) = (frame.capturedImage, frame.camera)
        let map = frame.sceneDepth ?? frame.smoothedSceneDepth
        let depth = map.flatMap { Picture.depth($0.depthMap, confidence: $0.confidenceMap) }
        guard let photo = Picture.jpeg(pixels) else { return false }
        let name = String(format: "%04d", number)
        let place = camera.transform.columns.3
        // The photo is stored as the sensor sees it. ARKit measures its camera in the same view: X right, Y up, looking along -Z.
        let entry = Scan.Frame(
            photo: "photos/\(name).jpg", depth: depth == nil ? nil : "depth/\(name).png",
            position: rounded(SIMD3(place.x, place.y, place.z)), rotation: turn(of: camera.transform),
            width: CVPixelBufferGetWidth(pixels), height: CVPixelBufferGetHeight(pixels),
            focal: SIMD2(rounded(camera.intrinsics[0][0]), rounded(camera.intrinsics[1][1])),
            center: SIMD2(rounded(camera.intrinsics[2][0]), rounded(camera.intrinsics[2][1])),
            exposure: camera.exposureDuration,
            iso: (frame.exifData["ISOSpeedRatings"] as? [NSNumber])?.first?.doubleValue,
            kelvin: frame.lightEstimate.map { Double($0.ambientColorTemperature) })
        return entry.isValid && (try? folder.add(entry, photo: photo, depth: depth)) != nil
    }

    private func checkPhone() {
        lastCheck = .now
        let heat = ProcessInfo.processInfo.thermalState
        if heat == .critical { return end(.hot) }
        if ScanFolder.freeSpace < Self.leastSpace / 2 { return end(.full) }
        if heat == .serious { notice = .warm } else if notice == .warm { notice = nil }
        if lastDraft.timeIntervalSinceNow < (heat == .serious ? -120 : -30) { saveDraft() }
    }

    private func end(_ reason: Notice) { Task { await finish(reason) } }

    // MARK: RoomPlan calls these on its own queues

    nonisolated func captureSession(_ session: RoomCaptureSession, didStartWith configuration: RoomCaptureSession.Configuration) {
        Task { @MainActor in
            // RoomPlan sets up the session for itself. Surface and depth are added without a new start.
            guard let more = self.session.configuration as? ARWorldTrackingConfiguration else { return }
            more.sceneReconstruction = .meshWithClassification
            more.frameSemantics.insert(.sceneDepth)
            self.session.run(more)
        }
    }

    nonisolated func captureSession(_ session: RoomCaptureSession, didUpdate room: CapturedRoom) {
        Task { @MainActor in if self.stage == .scanning { self.live = room } }
    }

    nonisolated func captureSession(_ session: RoomCaptureSession, didEndWith data: CapturedRoomData, error: (any Error)?) {
        Task { @MainActor in
            // RoomPlan stopped by itself, for example because the room is too large.
            guard self.stage == .scanning else { return }
            self.stage = .processing
            self.keepSurface()
            self.awaitRoom()
        }
    }

    nonisolated func captureView(shouldPresent roomDataForProcessing: CapturedRoomData, error: (any Error)?) -> Bool { true }

    nonisolated func captureView(didPresent processedResult: CapturedRoom, error: (any Error)?) {
        Task { @MainActor in self.add(error == nil ? processedResult : nil) }
    }
}
