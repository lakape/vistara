import ARKit
import RoomPlan

/// Scans with LiDAR: RoomPlan finds the rooms, ARKit the surface, and photos have depth.
final class Recorder: Recording, RoomCaptureViewDelegate, RoomCaptureSessionDelegate {
    static var isSupported: Bool {
        RoomCaptureSession.isSupported && ARWorldTrackingConfiguration.supportsSceneReconstruction(.meshWithClassification)
    }

    private let view: RoomCaptureView
    private let roomName: (CapturedRoom, Int) -> String

    private var done: [CapturedRoom] = []
    /// The room being scanned, as RoomPlan sees it so far.
    private var live: CapturedRoom?
    /// The surface of finished rooms. ARKit may drop it when the next room starts.
    private var surface: [UUID: ARMeshAnchor] = [:]
    private var instruction = RoomCaptureSession.Instruction.normal

    init(roomName: @escaping (CapturedRoom, Int) -> String) throws {
        self.roomName = roomName
        let session = ARSession()
        view = RoomCaptureView(frame: .zero, arSession: session)
        super.init(.rooms, session: session, folder: try ScanFolder.create())
        view.delegate = self
        view.captureSession.delegate = self
    }

    // RoomCaptureViewDelegate asks for NSCoding. A recording is never archived.
    nonisolated required init?(coder: NSCoder) { nil }
    nonisolated func encode(with coder: NSCoder) {}

    // MARK: Steps

    override var camera: UIView { view }

    override var isAlmostEmpty: Bool { state.roomPhotos < 5 || (live?.walls.count ?? 0) < 2 }

    override func run() {
        live = nil
        instruction = .normal
        var configuration = RoomCaptureSession.Configuration()
        // Its view would write its own hints over ours, in the language of the iPhone. `Coach` sees the same from the camera.
        configuration.isCoachingEnabled = false
        view.captureSession.run(configuration: configuration)
    }

    override func closeRoom() {
        keepSurface()
        view.captureSession.stop(pauseARSession: false)
        awaitRoom()
    }

    override func stop() {
        view.captureSession.stop(pauseARSession: true)
        super.stop()
    }

    private func awaitRoom() {
        let count = done.count
        Task {
            try? await Task.sleep(for: .seconds(40))
            if state.stage == .processing, done.count == count { add(nil) }
        }
    }

    private func add(_ room: CapturedRoom?) {
        guard state.stage == .processing else { return }
        // The live room stands in if the final pass found less than was already there.
        let best = [room, live].compactMap { $0 }.first { Scan.Room($0, name: "") != nil }
        if let best { done.append(best) }
        live = nil
        roomEnded(found: best != nil)
    }

    override func draft() -> @Sendable (ScanFolder) -> Void {
        keepSurface()
        let (rooms, surface) = (done + [live].compactMap { $0 }, Array(surface.values))
        let scan = Scan(id: folder.id,
                        rooms: rooms.enumerated().compactMap { Scan.Room($1, name: roomName($1, $0 + 1)) },
                        furniture: rooms.flatMap { $0.objects.map(Scan.Furniture.init) })
        return { folder in
            try? folder.save(draft: scan)
            try? folder.save(Mesh(surface))
        }
    }

    private func keepSurface() {
        for case let anchor as ARMeshAnchor in session.currentFrame?.anchors ?? [] { surface[anchor.identifier] = anchor }
    }

    override var advice: Hint? {
        switch instruction {
        case .moveCloseToWall: .closer
        case .moveAwayFromWall: .away
        case .slowDown: .slower
        case .turnOnLight: .light
        case .lowTexture: .plain
        default: nil
        }
    }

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
        Task { @MainActor in if self.state.stage == .scanning { self.live = room } }
    }

    nonisolated func captureSession(_ session: RoomCaptureSession, didProvide instruction: RoomCaptureSession.Instruction) {
        Task { @MainActor in self.instruction = instruction }
    }

    nonisolated func captureSession(_ session: RoomCaptureSession, didEndWith data: CapturedRoomData, error: (any Error)?) {
        Task { @MainActor in
            // RoomPlan stopped by itself, for example because the room is too large.
            guard self.state.stage == .scanning else { return }
            self.enter(.processing)
            self.keepSurface()
            self.awaitRoom()
        }
    }

    nonisolated func captureView(shouldPresent roomDataForProcessing: CapturedRoomData, error: (any Error)?) -> Bool { true }

    nonisolated func captureView(didPresent processedResult: CapturedRoom, error: (any Error)?) {
        Task { @MainActor in self.add(error == nil ? processedResult : nil) }
    }
}
