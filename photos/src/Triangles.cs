using System.Numerics;

namespace Vistara.Photos;

/// Finds the triangles of a surface that are near a place.
sealed class Triangles
{
    const float Side = 0.1f;
    readonly Vector3[] vertices;
    readonly int[] corners;
    readonly Dictionary<(int, int, int), List<int>> index = [];

    public Triangles(Vector3[] vertices, int[] corners)
    {
        (this.vertices, this.corners) = (vertices, corners);
        for (var t = 0; t < corners.Length / 3; t++)
        {
            var (low, high) = Box(t);
            foreach (var at in Cells(low, high, Side))
                if (index.TryGetValue(at, out var list))
                    list.Add(t);
                else
                    index[at] = [t];
        }
    }

    public int Count => corners.Length / 3;

    public (Vector3 Low, Vector3 High) Box(int t)
    {
        var (a, b, c) = (vertices[corners[t * 3]], vertices[corners[t * 3 + 1]], vertices[corners[t * 3 + 2]]);
        return (Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
    }

    public static IEnumerable<(int, int, int)> Cells(Vector3 low, Vector3 high, float side)
    {
        var (a, b) = (low / side, high / side);
        for (var z = (int)MathF.Floor(a.Z); z <= (int)MathF.Floor(b.Z); z++)
            for (var y = (int)MathF.Floor(a.Y); y <= (int)MathF.Floor(b.Y); y++)
                for (var x = (int)MathF.Floor(a.X); x <= (int)MathF.Floor(b.X); x++)
                    yield return (x, y, z);
    }

    public static (Vector3 Middle, Vector3 Normal) Face(Vector3 a, Vector3 b, Vector3 c)
    {
        var cross = Vector3.Cross(b - a, c - a);
        return ((a + b + c) / 3, cross.LengthSquared() > 1e-16f ? Vector3.Normalize(cross) : Vector3.Zero);
    }

    /// The nearest triangle within a distance, and only one that looks about the same way if a normal is given.
    public (int Triangle, float Distance)? Nearest(Vector3 p, float within, Vector3? normal = null)
    {
        var (best, found) = (within * within, -1);
        foreach (var at in Cells(p - new Vector3(within), p + new Vector3(within), Side))
            foreach (var t in index.GetValueOrDefault(at) ?? [])
            {
                var (a, b, c) = (vertices[corners[t * 3]], vertices[corners[t * 3 + 1]], vertices[corners[t * 3 + 2]]);
                if (Vector3.DistanceSquared(p, Nearest(p, a, b, c)) is var far && far < best && (normal is not { } n || Vector3.Dot(Face(a, b, c).Normal, n) > 0.5f))
                    (best, found) = (far, t);
            }
        return found < 0 ? null : (found, MathF.Sqrt(best));
    }

    /// How far a place is from the nearest of these triangles, below 0 behind it. Infinite beside the border of the surface, which would grow otherwise.
    public float Apart(Vector3 p, List<int> of)
    {
        var (best, side) = (float.PositiveInfinity, 1f);
        foreach (var t in of)
        {
            var (a, b, c) = (vertices[corners[t * 3]], vertices[corners[t * 3 + 1]], vertices[corners[t * 3 + 2]]);
            var way = p - Nearest(p, a, b, c);
            // Around a corner of a box, 3 sides are equally near and none lies straight below.
            if (way.LengthSquared() <= best * 1.0001f && Vector3.Dot(way, Face(a, b, c).Normal) is var up && (way.LengthSquared() < best * 0.9999f || MathF.Abs(up) > MathF.Abs(side)))
                (best, side) = (way.LengthSquared(), up);
        }
        return MathF.Abs(side) < 0.5f * MathF.Sqrt(best) ? float.PositiveInfinity : MathF.CopySign(MathF.Sqrt(best), side);
    }

    /// The place on a triangle that is nearest to p (Ericson 2005).
    static Vector3 Nearest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var (ab, ac, ap) = (b - a, c - a, p - a);
        var (d1, d2) = (Vector3.Dot(ab, ap), Vector3.Dot(ac, ap));
        if (d1 <= 0 && d2 <= 0)
            return a;
        var (d3, d4) = (Vector3.Dot(ab, p - b), Vector3.Dot(ac, p - b));
        if (d3 >= 0 && d4 <= d3)
            return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return a + ab * (d1 / (d1 - d3));
        var (d5, d6) = (Vector3.Dot(ab, p - c), Vector3.Dot(ac, p - c));
        if (d6 >= 0 && d5 <= d6)
            return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var sum = va + vb + vc;
        return sum > 0 ? a + ab * (vb / sum) + ac * (vc / sum) : a;
    }
}
