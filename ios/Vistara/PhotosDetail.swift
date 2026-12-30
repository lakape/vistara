import SwiftUI
import simd

/// A scan that is only photos so far: where they were taken, and all of them. There is nothing in 3D yet.
struct PhotosDetail: View {
    let folder: ScanFolder
    let scan: Scan
    let maps: [PhotoMap]

    private struct Open: Identifiable { let id: String }

    @EnvironmentObject private var settings: Settings
    @State private var open: Open?
    @State private var reader = PhotoReader()

    var body: some View {
        let shots = Shot.all(of: scan, in: folder)
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                if maps.isEmpty {
                    Text(settings.text("scan.photos.next")).font(.title3)
                } else {
                    PhotoMapCard(maps: maps)
                    Text(settings.text("scan.photos.next")).foregroundStyle(.secondary)
                }
                Text(settings.text("scan.photos", ["count": "\(shots.count)"])).font(.title3.bold()).accessibilityAddTraits(.isHeader)
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 3), spacing: 8) {
                    ForEach(shots) { shot in
                        Button { open = Open(id: shot.id) } label: {
                            Color(.secondarySystemBackground).aspectRatio(0.75, contentMode: .fit)
                                .overlay { ShotImage(shot: shot, size: 480, reader: reader).scaledToFill() }
                                .clipShape(.rect(cornerRadius: 8))
                                .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel(shot.label(settings))
                    }
                }
            }.padding()
        }
        .fullScreenCover(item: $open) { PhotoPager(shots: shots, at: $0.id) { open = nil } }
    }
}

/// One photo of a scan, and how to turn it.
struct Shot: Identifiable {
    let id: String
    let url: URL
    let turn: Image.Orientation
    let number: Int
    let count: Int

    static func all(of scan: Scan, in folder: ScanFolder) -> [Shot] {
        let turns = scan.frames.map(\.upright) + (scan.loose ?? []).map { _ in .up }
        return zip(scan.photos, turns).enumerated().map { index, photo in
            Shot(id: photo.0, url: folder.url.appending(path: photo.0), turn: photo.1, number: index + 1, count: turns.count)
        }
    }

    @MainActor func label(_ settings: Settings) -> String { settings.text("scan.photo", ["number": "\(number)", "count": "\(count)"]) }
}

/// Reads photos one after the other, away from the screen, and never larger than needed.
actor PhotoReader {
    private let cache = NSCache<NSURL, CGImage>()

    /// Bytes of the pictures that are kept.
    init(keeps: Int = 48_000_000) { cache.totalCostLimit = keeps }

    func read(_ url: URL, size: Int) -> CGImage? {
        // Somebody who scrolls fast is already somewhere else.
        guard !Task.isCancelled else { return nil }
        if let known = cache.object(forKey: url as NSURL) { return known }
        guard let image = autoreleasepool(invoking: { Picture.thumbnail(url, size: size) }) else { return nil }
        cache.setObject(image, forKey: url as NSURL, cost: image.bytesPerRow * image.height)
        return image
    }
}

/// Holds its picture only while it is on the screen.
private struct ShotImage: View {
    let shot: Shot
    let size: Int
    let reader: PhotoReader

    @State private var image: CGImage?

    var body: some View {
        ZStack {
            if let image {
                Image(decorative: image, scale: 1, orientation: shot.turn).resizable()
            } else {
                Color.clear
            }
        }
        .task {
            // One that was cancelled must not clear what a later one has read.
            if let read = await reader.read(shot.url, size: size), !Task.isCancelled { image = read }
        }
        .onDisappear { image = nil }
    }
}

/// One photo as large as the screen. The others are to its left and right.
struct PhotoPager: View {
    let shots: [Shot]
    @State var at: String?
    let onClose: () -> Void

    @EnvironmentObject private var settings: Settings
    /// A few photos of this size already take as much memory as the whole grid.
    @State private var reader = PhotoReader(keeps: 40_000_000)

    var body: some View {
        ScrollView(.horizontal) {
            LazyHStack(spacing: 0) {
                ForEach(shots) { shot in
                    VStack(spacing: 16) {
                        ShotImage(shot: shot, size: 2048, reader: reader).scaledToFit().frame(maxHeight: .infinity)
                        Text(shot.label(settings)).font(.headline).padding(.bottom)
                    }
                    .containerRelativeFrame([.horizontal, .vertical])
                    .accessibilityElement(children: .ignore)
                    .accessibilityAddTraits(.isImage)
                    .accessibilityLabel(shot.label(settings))
                }
            }.scrollTargetLayout()
        }
        .scrollTargetBehavior(.paging)
        .scrollPosition(id: $at)
        .scrollIndicators(.hidden)
        .safeAreaInset(edge: .top) {
            Button(action: onClose) { Text(settings.text("scan.close")).font(.headline).frame(minHeight: 32) }
                .buttonStyle(.borderedProminent)
                .padding().frame(maxWidth: .infinity, alignment: .trailing)
        }
        .background(.background)
        .accessibilityAction(.escape, onClose)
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
