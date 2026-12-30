import ARKit
import SceneKit

/// Scans without LiDAR: takes photos by itself and notes where each one was taken. One session runs through all rooms.
final class PhotoRecorder: Recording, ARSessionDelegate {
    private let view = ARSCNView()

    init(in root: URL = ScanFolder.root) throws {
        super.init(.photos, session: ARSession(), folder: try ScanFolder.create(in: root))
        view.session = session
        view.automaticallyUpdatesLighting = false
        session.delegate = self
    }

    override var camera: UIView { view }

    /// Neighbouring photos share about two thirds of the picture, and still more than half when the iPhone is warm.
    override var spacing: Float { state.notice == .warm ? 1 : 0.8 }

    override func run() {
        // The next room goes on in the same coordinates.
        guard session.configuration == nil else { return }
        let configuration = ARWorldTrackingConfiguration()
        configuration.worldAlignment = .gravity
        if let format = Self.best(ARWorldTrackingConfiguration.supportedVideoFormats) { configuration.videoFormat = format }
        session.run(configuration)
    }

    /// The largest 4:3 picture of the main camera, as it shows more of a room than 16:9. Beyond 5 megapixels a scan only gets
    /// heavier to send, and 60 pictures a second only heat the iPhone.
    private static func best(_ formats: [ARConfiguration.VideoFormat]) -> ARConfiguration.VideoFormat? {
        func pixels(_ format: ARConfiguration.VideoFormat) -> CGFloat { format.imageResolution.width * format.imageResolution.height }
        return formats
            .filter { $0.captureDeviceType == .builtInWideAngleCamera && abs($0.imageResolution.width * 3 - $0.imageResolution.height * 4) < 8 }
            .filter { pixels($0) <= 5_000_000 }
            .max { (pixels($0), -$0.framesPerSecond) < (pixels($1), -$1.framesPerSecond) }
    }

    // MARK: ARKit calls these on the main queue

    /// After a call or another app, the scan goes on in the same coordinates once the camera knows the place again.
    nonisolated func sessionShouldAttemptRelocalization(_ session: ARSession) -> Bool { true }

    nonisolated func session(_ session: ARSession, didFailWithError error: any Error) {
        Task { @MainActor in self.end(.broken) }
    }
}
