import Foundation
import simd

/// Turns a finished scan into rooms that look like the real ones: one surface from all depth pictures, painted with the photos.
/// It only reads. Knows nothing of files or of the screen.
struct Rebuild {
    /// How fine the result is.
    struct Detail {
        /// A cell of the surface, in metres. The sensor itself is about 2 cm off.
        var cell: Float = 0.022
        /// A pixel of the pictures, in metres, if they have room for that.
        var texel: Float = 0.004
        /// The pictures on the surface: how wide they are at most, and how many.
        var side = 4096
        var pictures = 3
        var triangles = 400_000

        static let full = Detail()
        /// For little memory.
        static let small = Detail(cell: 0.03, texel: 0.006, pictures: 1, triangles: 200_000)
    }

    let frames: [Scan.Frame]
    /// The surface the phone built while it scanned.
    let surface: Shape
    var detail = Detail.full
    let depth: (Scan.Frame) -> DepthPicture?
    /// About so wide if a width is given.
    let photo: (Scan.Frame, Int?) -> Pixels?

    /// Nil if there is nothing to build from. `save` gets the pictures one after the other.
    func run(_ work: Work, save: (Int, Pixels) throws -> Void) throws -> Painted? {
        work.step(to: 0.12)
        let known = surface.triangles.isEmpty ? nil : Surroundings(surface)
        // The place of a photo may be older than the last correction of the phone. Then neither its depth nor its colours fit.
        let views = try work.map(frames.count) { i -> (frame: Scan.Frame, eye: Eye, depth: DepthPicture)? in
            let (frame, eye) = (frames[i], Eye(frames[i]))
            guard let depth = frame.depth == nil ? nil : depth(frame) else { return (frame, eye, DepthPicture(width: 256, height: 192, values: Store(0, count: 256 * 192))) }
            return known.map { $0.apart(eye, depth) < 0.06 } ?? true ? (frame, eye, depth) : nil
        }.compactMap { $0 }
        guard !views.isEmpty else { return nil }

        var shape = try Volume.merge(views.map { ($0.eye, $0.depth) }, below: known, cell: detail.cell, work, until: (0.3, 0.38))
        guard !shape.triangles.isEmpty else { return nil }
        shape = try Thinner.thin(shape, cell: detail.cell, error: detail.cell / 4, most: detail.triangles, work, until: (0.48, 0.53))
        let atlas = try Atlas(shape, texel: detail.texel, side: detail.side, most: detail.pictures, work)

        try work.each(views.count) { i in Self.look(views[i].eye, views[i].depth, shape) }
        let painter = Painter(atlas, views.map(\.eye), views.map(\.depth), work)
        try painter.paint(light: views.map { v in v.frame.exposure.flatMap { t in v.frame.iso.map { t * $0 } } }, until: (0.58, 0.68, 0.94)) { photo(views[$0].frame, $1) }
        work.step(to: 1)
        for (i, page) in atlas.pages.enumerated() {
            try save(i, Pixels(width: page.width, height: page.height, values: painter.pictures[i]))
        }
        return atlas.unfolded()
    }

    /// Changes a depth picture into what the finished surface shows from there, and 0 where the sensor saw something else.
    private static func look(_ eye: Eye, _ picture: DepthPicture, _ shape: Shape) {
        let (width, height) = (picture.width, picture.height)
        let size = SIMD2(Float(width), Float(height))
        let near = Store(Float.infinity, count: width * height)
        var spots = [SIMD3<Float>](repeating: .zero, count: shape.vertices.count)
        for i in shape.vertices.indices {
            let p = eye.see(shape.vertices[i])
            spots[i] = [p.x * size.x, p.y * size.y, p.z]
        }
        for t in shape.triangles {
            let (a, b, c) = (spots[Int(t.x)], spots[Int(t.y)], spots[Int(t.z)])
            guard min(a.z, b.z, c.z) > 0.05 else { continue }
            guard max(a.x, b.x, c.x) > 0, max(a.y, b.y, c.y) > 0, min(a.x, b.x, c.x) < size.x, min(a.y, b.y, c.y) < size.y else { continue }
            Atlas.raster([a.x, a.y], [b.x, b.y], [c.x, c.y], width, height) { x, y, p, q, r in
                // Not the depth but its inverse is even across a picture.
                let z = 1 / (p / a.z + q / b.z + r / c.z)
                if z < near.at[y * width + x] { near.at[y * width + x] = z }
            }
        }
        for i in 0..<near.count {
            let (built, measured) = (near[i], Float(picture.values[i]) / 1000)
            let fits = built < 60 && (measured == 0 || abs(built - measured) < 0.05 + 0.03 * built)
            picture.values[i] = fits ? UInt16(built * 1000) : 0
        }
    }
}
