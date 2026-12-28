using System.Numerics;

namespace Vistara.Photos;

/// Finds out how the model lies: which way is up, where the floor is, and how the walls run.
static class Axes
{
    public const byte Wall = 1, Floor = 2, Ceiling = 3;

    /// Nobody tilts a camera sideways for long, so its horizontal edge is level in almost every photo, whether it looks ahead or down.
    /// Photos that all look the same way leave a choice. There the upper edge of the photos decides.
    public static Vector3 Up(IReadOnlyList<View> views)
    {
        var sum = new double[3, 3];
        var mean = views.Aggregate(Vector3.Zero, (s, v) => s + v.Up) / views.Count;
        foreach (var view in views)
            for (var i = 0; i < 3; i++)
                for (var k = 0; k < 3; k++)
                    sum[i, k] += view.Right[i] * (double)view.Right[k] - 0.2 * mean[i] * mean[k];
        var (values, vectors) = Linear.Eigen(sum);
        var best = Array.IndexOf(values, values.Min());
        var up = Vector3.Normalize(new((float)vectors[0, best], (float)vectors[1, best], (float)vectors[2, best]));
        return views.Sum(v => Vector3.Dot(v.Up, up) - 0.5f * Vector3.Dot(v.Ahead, up)) < 0 ? -up : up;
    }

    /// Turns the model, which is already about upright, so that the floor is level at zero and the main walls run along the axes.
    /// Upright is for a model whose up is known. Its ground may be a slope.
    public static Similarity Straighten(Vector3[] vertices, int[] triangles, bool upright)
    {
        var (centers, normals, areas) = Faces(vertices, triangles);
        // Floors and ceilings, closer to level with every round.
        var up = Vector3.UnitY;
        foreach (var degrees in upright ? [] : new[] { 15f, 10, 6, 4, 3, 3 })
        {
            var (least, sum) = (MathF.Cos(degrees * MathF.PI / 180), Vector3.Zero);
            for (var t = 0; t < areas.Length; t++)
                if (Vector3.Dot(normals[t], up) is var dot && MathF.Abs(dot) > least)
                    sum += normals[t] * areas[t] * MathF.Sign(dot);
            if (sum.LengthSquared() > 0)
                up = Vector3.Normalize(sum);
        }
        var level = Linear.Between(up, Vector3.UnitY);

        double x = 0, z = 0;
        for (var t = 0; t < areas.Length; t++)
        {
            var normal = Vector3.Transform(normals[t], level);
            if (MathF.Abs(normal.Y) > 0.2f)
                continue;
            var angle = Math.Atan2(normal.X, normal.Z) * 4;
            (x, z) = (x + areas[t] * Math.Cos(angle), z + areas[t] * Math.Sin(angle));
        }
        var turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(-Math.Atan2(z, x) / 4)) * level);

        for (var t = 0; t < areas.Length; t++)
            (centers[t], normals[t]) = (Vector3.Transform(centers[t], turn), Vector3.Transform(normals[t], turn));
        var floor = FloorLevel(centers, normals, areas);
        return new Similarity(1, turn, new Vector3(0, -floor, 0));
    }

    /// The lowest level that holds a good part of everything that points up. A table is higher and smaller.
    static float FloorLevel(Vector3[] centers, Vector3[] normals, float[] areas)
    {
        var peaks = Peaks(areas.Length, t => normals[t].Y > 0.9f, t => centers[t].Y, areas);
        return peaks.Count == 0 ? centers.Length == 0 ? 0 : centers.Min(c => c.Y) : peaks.Where(p => p.Area >= peaks[0].Area * 0.3f).Min(p => p.At);
    }

    /// The classes of mesh.ply. Y is up and the floor lies at zero.
    public static byte[] Classes(Vector3[] vertices, int[] triangles)
    {
        var (centers, normals, areas) = Faces(vertices, triangles);
        var classes = new byte[areas.Length];
        var down = Peaks(areas.Length, t => normals[t].Y < -0.9f && centers[t].Y > 1.9f, t => centers[t].Y, areas);
        float? top = down.Count > 0 && down[0].Area > 1 ? down[0].At : null;
        for (var t = 0; t < classes.Length; t++)
            if (normals[t].Y > 0.8f && MathF.Abs(centers[t].Y) < 0.06f)
                classes[t] = Floor;
            else if (normals[t].Y < -0.8f && top is { } ceiling && MathF.Abs(centers[t].Y - ceiling) < 0.08f)
                classes[t] = Ceiling;

        // A wall is a large upright plane that reaches up to the ceiling. Without one, 2 metres are enough.
        // Only the parts that do are wall: the back of a sofa may lie in the same plane.
        var high = top is { } h ? h - 0.35f : 2;
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ })
            foreach (var (at, area) in Peaks(areas.Length, t => Vector3.Dot(normals[t], axis) > 0.9f, t => Vector3.Dot(centers[t], axis), areas).Where(p => p.Area > 1))
            {
                bool Here(int t) => Vector3.Dot(normals[t], axis) > 0.8f && MathF.Abs(Vector3.Dot(centers[t], axis) - at) < 0.06f;
                int Column(int t) => (int)MathF.Floor((axis.X != 0 ? centers[t].Z : centers[t].X) * 4);
                var tall = new HashSet<int>();
                for (var t = 0; t < classes.Length; t++)
                    if (centers[t].Y > high && Here(t))
                        tall.Add(Column(t));
                for (var t = 0; t < classes.Length; t++)
                    if (classes[t] == 0 && Here(t) && tall.Contains(Column(t)))
                        classes[t] = Wall;
            }
        return classes;
    }

    /// Places where much of the surface lies in one plane, at least 15 cm apart, the largest first.
    static List<(float At, float Area)> Peaks(int count, Func<int, bool> wanted, Func<int, float> place, float[] areas)
    {
        var bins = new Dictionary<int, float>();
        for (var t = 0; t < count; t++)
            if (wanted(t))
            {
                var bin = (int)MathF.Round(place(t) * 100);
                bins[bin] = bins.GetValueOrDefault(bin) + areas[t];
            }
        var peaks = new List<(float At, float Area)>();
        foreach (var (bin, area) in bins.Keys.Select(b => (b, Enumerable.Range(b - 4, 9).Sum(i => bins.GetValueOrDefault(i)))).OrderByDescending(p => p.Item2))
            if (peaks.All(p => MathF.Abs(p.At - bin / 100f) >= 0.15f) && area > 0)
                peaks.Add((Enumerable.Range(bin - 4, 9).Sum(i => i * bins.GetValueOrDefault(i)) / area / 100, area));
        return peaks;
    }

    static (Vector3[] Centers, Vector3[] Normals, float[] Areas) Faces(Vector3[] vertices, int[] triangles)
    {
        var count = triangles.Length / 3;
        var (centers, normals, areas) = (new Vector3[count], new Vector3[count], new float[count]);
        for (var t = 0; t < count; t++)
        {
            var (a, b, c) = (vertices[triangles[t * 3]], vertices[triangles[t * 3 + 1]], vertices[triangles[t * 3 + 2]]);
            var cross = Vector3.Cross(b - a, c - a);
            var length = cross.Length();
            (centers[t], normals[t], areas[t]) = ((a + b + c) / 3, length > 1e-12f ? cross / length : Vector3.Zero, length / 2);
        }
        return (centers, normals, areas);
    }
}
