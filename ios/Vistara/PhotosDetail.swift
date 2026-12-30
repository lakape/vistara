import SwiftUI
import simd

/// A scan that is only photos so far. It shows some of them, because there is nothing in 3D yet.
struct PhotosDetail: View {
    let folder: ScanFolder
    let scan: Scan

    private struct Shot: Identifiable {
        let id: String
        let image: CGImage
        let turn: Image.Orientation
    }

    private nonisolated static let most = 9

    @EnvironmentObject private var settings: Settings
    @State private var shots: [Shot] = []

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Text(settings.text("scan.photos.next")).font(.title3)
                Text(settings.text("scan.photos", ["count": "\(scan.photos.count)"])).foregroundStyle(.secondary)
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 3), spacing: 8) {
                    ForEach(shots) { shot in
                        Color.clear.aspectRatio(0.75, contentMode: .fit)
                            .overlay { Image(decorative: shot.image, scale: 1, orientation: shot.turn).resizable().scaledToFill() }
                            .clipShape(.rect(cornerRadius: 8))
                    }
                }
            }.padding()
        }
        .task { await load() }
    }

    private func load() async {
        let (folder, scan) = (folder, scan)
        shots = await Task.detached(priority: .userInitiated) {
            let turns = Dictionary(scan.frames.map { ($0.photo, $0.upright) }) { first, _ in first }
            return Self.some(of: scan.photos).compactMap { name in
                Picture.thumbnail(folder.url.appending(path: name), size: 480).map { Shot(id: name, image: $0, turn: turns[name] ?? .up) }
            }
        }.value
    }

    /// Spread over the whole scan.
    nonisolated private static func some(of photos: [String]) -> [String] {
        photos.count <= most ? photos : (0..<most).map { photos[$0 * photos.count / most] }
    }
}

extension Scan.Frame {
    /// How to turn the photo so that up is up. It is stored as the sensor sees it, which lies on its side when the iPhone is held upright.
    var upright: Image.Orientation {
        // Where up is in the picture, X to its right and Y to its top.
        let up = simd_quatd(vector: rotation).inverse.act([0, 1, 0])
        if abs(up.x) > abs(up.y) { return up.x > 0 ? .left : .right }
        return up.y < 0 ? .down : .up
    }
}
