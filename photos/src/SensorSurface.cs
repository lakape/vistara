using System.Numerics;
using Vistara.Core;

namespace Vistara.Photos;

/// Builds the surface of a scan again from its depth pictures. The phone had to do that while it was carried around, with triangles of a few centimetres.
/// Here all pictures count at once. What none of them shows stays as the phone saw it, and so does the place in the room.
static class SensorSurface
{
    /// A cell of the new surface, in metres. A finer one is no closer to the truth: the sensor itself is about 2 cm off.
    const float Cell = 0.02f;
    /// The place of a photo may be older than the last correction of the phone. Its depth then lies beside the surface and would double the walls.
    const float Astray = 0.06f;
    const float Near = 0.1f;

    public static Mesh Make(string folder, Action<double> progress, CancellationToken cancel)
    {
        var scan = ProjectFolder.ReadScan(folder);
        var frames = scan.Frames.Where(f => f.Depth != null).ToArray();
        if (!scan.HasMesh || frames.Length == 0)
            throw new Problem("no_surface");
        var old = Ply.Read(Path.Combine(folder, Scan.Mesh));
        Vector3[] vertices = [.. old.Positions.Chunk(3).Select(p => new Vector3(p[0], p[1], p[2]))];
        var known = new Triangles(vertices, old.Triangles);

        var read = new DepthMap?[frames.Length];
        var done = 0;
        Parallel.For(0, frames.Length, new ParallelOptions { CancellationToken = cancel }, i =>
        {
            var millimetres = ColorFiles.ReadDepth(Path.Combine(folder, frames[i].Depth!), out var width, out var height);
            var map = DepthMap.From(Places.Seen(frames[i]), width, height, [.. millimetres.Select(m => m / 1000f)], true);
            read[i] = Apart(map, known) < Astray ? map : null;
            progress(0.3 * Interlocked.Increment(ref done) / frames.Length);
        });
        DepthMap[] maps = [.. read.OfType<DepthMap>()];
        var usual = Linear.Median(maps.SelectMany(m => m.Depth.Where((d, i) => d > 0 && i % 97 == 0)));
        if (!float.IsFinite(usual))
            throw new Problem("no_surface");

        var views = maps.AsParallel().AsOrdered().WithCancellation(cancel).Select(m => (m, m.Clean(usual * 4))).ToArray();
        var (made, triangles) = Volume.Merge(views, Cell, 1 / MathF.Pow(usual * 2.5f, 2), cancel, known);
        progress(0.9);
        var classes = new byte[triangles.Length / 3];
        if (old.Classes is { } of)
            Parallel.For(0, classes.Length, i =>
            {
                var (middle, normal) = Triangles.Face(made[triangles[i * 3]], made[triangles[i * 3 + 1]], made[triangles[i * 3 + 2]]);
                // The phone knows what is a table and what is a wall. The nearest triangle that looks the same way says it.
                classes[i] = known.Nearest(middle, Near, normal) is var (t, _) ? of[t] : (byte)0;
            });
        return new Mesh([.. made.SelectMany(v => new[] { v.X, v.Y, v.Z })], triangles, null, classes);
    }

    /// How far a depth picture lies from the surface, as the median of some of its pixels.
    static float Apart(DepthMap map, Triangles known)
    {
        var far = new List<float>();
        for (var i = 0; i < map.Depth.Length; i += 499)
            if (map.Depth[i] > 0)
                far.Add(known.Nearest(map.Point(i % map.Width, i / map.Width, map.Depth[i]), Near) is var (_, distance) ? distance : Near);
        return far.Count == 0 ? float.MaxValue : Linear.Median(far);
    }
}
