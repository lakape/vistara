using System.Numerics;

namespace Vistara.Photos;

/// Every photo is a few percent off in its own way, and where nothing was compared, nothing corrects that. A piece of furniture that 10 photos
/// show would then be there 10 times, a few centimetres apart. So before they are merged, the depth maps look at each other:
/// each one bends towards the mean of all that see the same surface.
static class Agreement
{
    /// Pixels between two samples.
    const int Step = 4;

    /// How far two views may be apart to mean the same surface, as a share of the distance, and how smoothly a view bends, as a share of its width.
    static readonly (float Apart, float Smooth)[] Rounds = [(0.12f, 0.12f), (0.1f, 0.08f), (0.08f, 0.05f), (0.06f, 0.035f), (0.05f, 0.025f), (0.04f, 0.02f)];

    public static void Reach(DepthMap[] maps, IReadOnlyList<Vector3> points, CancellationToken cancel)
    {
        var changed = new double[maps.Length * Shapes];
        foreach (var (apart, unsure) in Together)
        {
            cancel.ThrowIfCancellationRequested();
            Settle(maps, points, apart, unsure, changed);
        }
        foreach (var (apart, smooth) in Rounds)
        {
            cancel.ThrowIfCancellationRequested();
            var normals = maps.AsParallel().AsOrdered().Select(m => m.Normals(Step)).ToArray();
            var wishes = maps.AsParallel().AsOrdered().Select((m, i) => Wishes(maps, normals, i, apart)).ToArray();
            Parallel.For(0, maps.Length, i => maps[i].Follow(wishes[i], points, smooth));
        }
    }

    /// How far surfaces may be apart to count as the same, and how far they usually are, as shares of the distance.
    static readonly (float Apart, float Unsure)[] Together = [(0.3f, 0.075f), (0.3f, 0.05f), (0.25f, 0.04f), (0.2f, 0.03f), (0.15f, 0.02f), (0.12f, 0.015f), (0.1f, 0.015f), (0.1f, 0.015f)];

    /// What a photo can be wrong by: its size, and that growing to one side.
    const int Shapes = 3;
    static double[] Shape(DepthMap map, int x, int y) => [1, 2.0 * x / map.Width - 1, 2.0 * y / map.Height - 1];

    /// How far a photo usually is from what the network and the shared points said together, and how much it grows to one side.
    const double Size = 0.1, Tilt = 0.01;

    /// All photos at once: each gets the size at which its surfaces meet those of the others, the points it shares and, a little, what the network said.
    /// One photo alone may be 20 % off, but not all in the same direction.
    static void Settle(DepthMap[] maps, IReadOnlyList<Vector3> points, float apart, float unsure, double[] changed)
    {
        // Neighbouring pixels are wrong together, so many of them say no more than a few.
        const int Rare = 8, Seen = 20, Shared = 400;
        const int k = Shapes;
        var n = maps.Length;
        var normals = maps.AsParallel().AsOrdered().Select(m => m.Normals(Step)).ToArray();
        var (left, right) = (new double[n * k, n * k], new double[n * k]);
        for (var i = 0; i < n * k; i++)
            right[i] = -changed[i] * (left[i, i] = Math.Pow(i % k == 0 ? Size : Tilt, -2));
        Parallel.For(0, n, me =>
        {
            var map = maps[me];
            var pairs = new List<(double[] Mine, double[] Theirs, double Gap, double Weight)>?[n];
            for (var y = Rare / 2; y < map.Height; y += Rare)
                for (var x = Rare / 2; x < map.Width; x += Rare)
                {
                    var depth = map.Depth[y * map.Width + x];
                    var normal = normals[me][Sample(map, x, y)];
                    if (depth <= 0 || normal == default)
                        continue;
                    var ray = map.Point(x, y, depth) - map.View.Position;
                    for (var i = 0; i < n; i++)
                    {
                        if (i == me || maps[i].Project(map.View.Position + ray) is not var (ox, oy, z) || maps[i].Depth[oy * maps[i].Width + ox] is not (> 0 and var seen) || MathF.Abs(seen - z) > z * apart)
                            continue;
                        var other = normals[i][Sample(maps[i], ox, oy)];
                        if (Vector3.Dot(other, normal) < 0.8f)
                            continue;
                        var theirs = maps[i].Point(ox, oy, seen) - maps[i].View.Position;
                        var gap = Vector3.Dot(other, maps[i].View.Position + theirs - map.View.Position - ray);
                        // Both changes together close the gap.
                        var (a, b) = (Vector3.Dot(other, ray), Vector3.Dot(other, theirs));
                        var near = unsure * (ray.Length() + theirs.Length()) / 2;
                        var weight = 1 / (1 + gap * gap / (near * near)) / (near * near);
                        (pairs[i] ??= []).Add(([.. Shape(map, x, y).Select(v => v * a)], [.. Shape(maps[i], ox, oy).Select(v => -v * b)], gap, weight));
                    }
                }
            var ratios = map.Ratios(points).Where(r => r.Ratio is > 0.6f and < 1.6f).ToArray();
            lock (left)
            {
                for (var i = 0; i < n; i++)
                {
                    if (pairs[i] is not { Count: > Seen } seen)
                        continue;
                    var share = (double)Seen / seen.Count;
                    foreach (var (mine, theirs, gap, weight) in seen)
                        for (var p = 0; p < 2 * k; p++)
                        {
                            var (row, value) = p < k ? (me * k + p, mine[p]) : (i * k + p - k, theirs[p - k]);
                            right[row] += value * gap * weight * share;
                            for (var q = 0; q < 2 * k; q++)
                                left[row, q < k ? me * k + q : i * k + q - k] += value * (q < k ? mine[q] : theirs[q - k]) * weight * share;
                        }
                }
                var most = Math.Min(1, (double)Shared / Math.Max(1, ratios.Length)) / (0.05 * 0.05);
                foreach (var (x, y, ratio) in ratios)
                {
                    var (shape, off) = (Shape(map, x, y), Math.Log(ratio));
                    var weight = most / (1 + off * off / 0.01);
                    for (var p = 0; p < k; p++)
                    {
                        right[me * k + p] += shape[p] * off * weight;
                        for (var q = 0; q < k; q++)
                            left[me * k + p, me * k + q] += shape[p] * shape[q] * weight;
                    }
                }
            }
        });
        var change = Linear.Solve(left, right);
        for (var i = 0; i < change.Length; i++)
            changed[i] += change[i];
        Parallel.For(0, n, me =>
        {
            var map = maps[me];
            for (var y = 0; y < map.Height; y++)
                for (var x = 0; x < map.Width; x++)
                    map.Depth[y * map.Width + x] *= (float)Math.Exp(Math.Clamp(Shape(map, x, y).Select((v, p) => v * change[me * k + p]).Sum(), -0.4, 0.4));
        });
    }

    /// By how much the depth of a view should change at its samples, as a logarithm, and how sure that is.
    static List<(int X, int Y, float Off, float Weight)> Wishes(DepthMap[] maps, Vector3[][] normals, int me, float apart)
    {
        var (map, wishes) = (maps[me], new List<(int, int, float, float)>());
        for (var y = Step / 2; y < map.Height; y += Step)
            for (var x = Step / 2; x < map.Width; x += Step)
            {
                var depth = map.Depth[y * map.Width + x];
                var normal = normals[me][Sample(map, x, y)];
                if (depth <= 0 || normal == default)
                    continue;
                var point = map.Point(x, y, depth);
                var ray = point - map.View.Position;
                var (sum, weight) = (0f, Sure(ray, normal));
                for (var i = 0; i < maps.Length; i++)
                {
                    if (i == me || maps[i].Project(point) is not var (ox, oy, z) || maps[i].Depth[oy * maps[i].Width + ox] is not (> 0 and var seen) || MathF.Abs(seen - z) > z * apart)
                        continue;
                    var other = normals[i][Sample(maps[i], ox, oy)];
                    if (Vector3.Dot(other, normal) < 0.8f)
                        continue;
                    // How far along my ray the surface of the other lies.
                    var away = maps[i].Point(ox, oy, seen) - point;
                    var off = Vector3.Dot(other, away) / Vector3.Dot(other, ray);
                    if (!(MathF.Abs(off) < apart))
                        continue;
                    var sure = Sure(maps[i].Point(ox, oy, seen) - maps[i].View.Position, other);
                    sum += sure * MathF.Log(1 + off);
                    weight += sure;
                }
                if (weight > 0)
                    wishes.Add((x, y, sum / weight, 1));
            }
        return wishes;
    }

    static int Sample(DepthMap map, int x, int y) => Math.Min(y / Step, map.Height / Step - 1) * (map.Width / Step) + Math.Min(x / Step, map.Width / Step - 1);

    /// A surface that is near and faces the camera counts most.
    static float Sure(Vector3 ray, Vector3 normal) => MathF.Abs(Vector3.Dot(ray, normal)) / MathF.Pow(ray.Length(), 3);
}
