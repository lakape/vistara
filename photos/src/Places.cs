using System.Globalization;
using System.Numerics;
using Vistara.Core;

namespace Vistara.Photos;

/// Where a phone was when it took each photo, to a few centimetres. So nothing has to be found out from the photos alone:
/// none is lost because it shares too little with the others, the size is right, and so is the way up.
sealed class Places(IReadOnlyDictionary<string, Frame> frames)
{
    /// Photos that see the same are compared, at most this many with each.
    const int Neighbours = 25;

    /// From the folder of a scan. Null if it does not say where its photos were taken.
    public static Places? Read(string? folder)
    {
        if (folder == null)
            return null;
        var frames = ProjectFolder.ReadScan(folder).Frames;
        return frames.Count == 0 ? null : new(frames.ToDictionary(f => Path.GetFileName(f.Photo)));
    }

    /// What the camera of a frame sees. No points: nothing was compared with other photos.
    public static View Seen(Frame f) => new(Path.GetFileName(f.Photo), new(f.Width, f.Height, [f.Focal.X, f.Focal.Y, f.Center.X, f.Center.Y]), Turn(f), Position(f), []);

    public bool Know(IEnumerable<Photo> photos) => photos.All(p => frames.ContainsKey(p.File));

    static Vector3 Position(Frame f) => new((float)f.Position.X, (float)f.Position.Y, (float)f.Position.Z);

    /// A frame looks along negative Z with Y up, COLMAP along positive Z with Y down: half a turn around X.
    static Quaternion Turn(Frame f) =>
        Quaternion.Normalize(new Quaternion((float)f.Rotation.X, (float)f.Rotation.Y, (float)f.Rotation.Z, (float)f.Rotation.W) * new Quaternion(1, 0, 0, 0));

    /// A model without points as COLMAP reads it. Every photo has its own camera, as a phone focuses anew for each.
    public void Write(string folder, IReadOnlyList<Photo> photos)
    {
        static string Line(params IEnumerable<object> values) => string.Join(' ', values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "cameras.txt"), photos.Select((p, i) =>
            Line([i + 1, "PINHOLE", Math.Round(p.Width / p.Shrink), Math.Round(p.Height / p.Shrink), .. Lens(p)])));
        File.WriteAllLines(Path.Combine(folder, "images.txt"), photos.SelectMany((p, i) =>
        {
            var into = Quaternion.Conjugate(Turn(frames[p.File]));
            var move = -Vector3.Transform(Position(frames[p.File]), into);
            return new[] { Line(i + 1, into.W, into.X, into.Y, into.Z, move.X, move.Y, move.Z, i + 1, p.Number + ".jpg"), "" };
        }));
        File.WriteAllText(Path.Combine(folder, "points3D.txt"), "");
    }

    /// Focal lengths and centre in pixels of the working copy.
    public object[] Lens(Photo p) => [.. new[] { frames[p.File].Focal.X, frames[p.File].Focal.Y, frames[p.File].Center.X, frames[p.File].Center.Y }.Select(v => (object)(v / p.Shrink))];

    /// Which photos can show the same, one pair in a line.
    public string[] Pairs(IReadOnlyList<Photo> photos)
    {
        var views = photos.Select(p => (Place: Position(frames[p.File]), Ahead: Vector3.Transform(Vector3.UnitZ, Turn(frames[p.File])))).ToArray();
        var pairs = new HashSet<(int, int)>();
        for (var i = 0; i < views.Length; i++)
            foreach (var k in Enumerable.Range(0, views.Length).Where(k => k != i).Select(k => (k, far: Apart(i, k))).Where(x => x.far < 4).OrderBy(x => x.far).Take(Neighbours).Select(x => x.k))
                pairs.Add((Math.Min(i, k), Math.Max(i, k)));
        return [.. pairs.Order().Select(p => $"{photos[p.Item1].Number}.jpg {photos[p.Item2].Number}.jpg")];

        // 25 degrees count as much as a metre. Photos taken one after the other are always compared.
        float Apart(int i, int k) => Math.Abs(i - k) <= 3 ? 0 :
            Vector3.Distance(views[i].Place, views[k].Place) + MathF.Acos(Math.Clamp(Vector3.Dot(views[i].Ahead, views[k].Ahead), -1, 1)) * (180 / MathF.PI / 25);
    }

    /// From a model into the real room. Null if the two have nothing in common. The place in the room does not matter.
    public Similarity? Fit(IReadOnlyList<(View View, Photo Photo)> views)
    {
        var known = views.Where(v => frames.ContainsKey(v.Photo.File)).Select(v => (v.View, Frame: frames[v.Photo.File])).ToArray();
        if (known.Length < 3)
            return null;
        var sum = Vector4.Zero;
        foreach (var (view, frame) in known)
        {
            var q = Turn(frame) * Quaternion.Conjugate(view.Turn);
            var v = new Vector4(q.X, q.Y, q.Z, q.W);
            sum += Vector4.Dot(sum, v) < 0 ? -v : v;
        }
        // Far below 1 means that every photo says something else.
        if (sum.Length() < known.Length * 0.9f)
            return null;
        var turn = Quaternion.Normalize(new(sum.X, sum.Y, sum.Z, sum.W));
        var (from, to) = (Middle(known.Select(k => k.View.Position)), Middle(known.Select(k => Position(k.Frame))));
        var (before, after) = (known.Sum(k => Vector3.Distance(k.View.Position, from)), known.Sum(k => Vector3.Distance(Position(k.Frame), to)));
        return before > 0 && after > 0 ? new Similarity(after / before, turn, Vector3.Zero) : null;

        static Vector3 Middle(IEnumerable<Vector3> points) => points.Aggregate(Vector3.Zero, (s, p) => s + p) / points.Count();
    }
}
