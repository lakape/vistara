using System.Numerics;

namespace Vistara.Photos;

/// Merges depth maps into one surface: a grid holds how far each place is from the surface, as the mean of all views (Curless and Levoy 1996).
/// Only blocks near a surface exist.
sealed class Volume
{
    const int Side = 8;
    readonly float cell;
    readonly Dictionary<(int X, int Y, int Z), int> index = [];
    readonly (int X, int Y, int Z)[] places;
    readonly float[][] distances;
    readonly float[][] weights;

    /// Least is the weight a surface needs. A view from distance z adds 1 / z², and less if it sees the surface from the side.
    /// Below is a surface that counts where no view says anything else.
    public static (Vector3[] Vertices, int[] Triangles) Merge(IReadOnlyList<(DepthMap Map, float[] Depth)> views, float cell, float least, CancellationToken cancel, Triangles? below = null) =>
        new Volume(views, cell, least, below, cancel).Surface(least);

    Volume(IReadOnlyList<(DepthMap Map, float[] Depth)> views, float cell, float least, Triangles? below, CancellationToken cancel)
    {
        this.cell = cell;
        var band = cell * 3;
        var facing = views.Select(v => v.Map.Facing()).ToArray();
        var parallel = new ParallelOptions { CancellationToken = cancel };

        Parallel.ForEach(views, parallel, view =>
        {
            var touched = new HashSet<(int, int, int)>();
            for (var y = 0; y < view.Map.Height; y += 2)
                for (var x = 0; x < view.Map.Width; x += 2)
                {
                    var d = view.Depth[y * view.Map.Width + x];
                    if (d <= 0)
                        continue;
                    for (var step = -1; step <= 1; step++)
                        touched.Add(Block(view.Map.Point(x, y, d + step * band)));
                }
            lock (index)
                foreach (var block in touched)
                    index.TryAdd(block, 0);
        });
        var under = new Dictionary<(int, int, int), List<int>>();
        for (var t = 0; t < below?.Count; t++)
        {
            var (low, high) = below.Box(t);
            foreach (var at in Triangles.Cells(low - new Vector3(band), high + new Vector3(band), Side * cell))
            {
                index.TryAdd(at, 0);
                if (under.TryGetValue(at, out var list))
                    list.Add(t);
                else
                    under[at] = [t];
            }
        }
        places = [.. index.Keys.Order()];
        for (var i = 0; i < places.Length; i++)
            index[places[i]] = i;
        (distances, weights) = (new float[places.Length][], new float[places.Length][]);

        Parallel.For(0, places.Length, parallel, i =>
        {
            var (sum, weight) = (new float[Side * Side * Side], new float[Side * Side * Side]);
            var corner = new Vector3(places[i].X, places[i].Y, places[i].Z) * Side * cell;
            var middle = corner + new Vector3(Side * cell / 2);
            var radius = Side * cell * 0.87f;
            for (var n = 0; n < views.Count; n++)
            {
                var (map, depth) = views[n];
                var p = map.View.ToCamera(middle);
                var edge = map.Direction(0, 0);
                if (p.Z < -radius || MathF.Abs(p.X) - radius * 2 > (p.Z + radius) * MathF.Abs(edge.X) * 1.1f || MathF.Abs(p.Y) - radius * 2 > (p.Z + radius) * MathF.Abs(edge.Y) * 1.1f)
                    continue;
                for (var k = 0; k < sum.Length; k++)
                {
                    if (map.Project(corner + new Vector3(k % Side, k / Side % Side, k / Side / Side) * cell) is not var (x, y, z) || depth[y * map.Width + x] is not (> 0 and var d))
                        continue;
                    // Along the ray, not along the axis: otherwise walls at the edge of a photo get too thick.
                    var distance = (d - z) * map.Direction(x, y).Length();
                    if (distance < -band)
                        continue;
                    var w = facing[n][y * map.Width + x] / (d * d);
                    sum[k] += w * MathF.Min(1, distance / band);
                    weight[k] += w;
                }
            }
            if (under.TryGetValue(places[i], out var near))
                for (var k = 0; k < sum.Length; k++)
                    if (below!.Apart(corner + new Vector3(k % Side, k / Side % Side, k / Side / Side) * cell, near) is var distance && MathF.Abs(distance) < band)
                    {
                        sum[k] += least * distance / band;
                        weight[k] += least;
                    }
            for (var k = 0; k < sum.Length; k++)
                sum[k] /= MathF.Max(weight[k], 1e-12f);
            (distances[i], weights[i]) = (sum, weight);
        });
    }

    (int, int, int) Block(Vector3 p)
    {
        p /= Side * cell;
        return ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
    }

    /// One vertex per cell that the surface crosses, one square per edge that it crosses (surface nets).
    (Vector3[] Vertices, int[] Triangles) Surface(float least)
    {
        const int Wide = Side + 2;
        static int At(int x, int y, int z) => ((z + 1) * Wide + y + 1) * Wide + x + 1;
        var parts = new (List<Vector3> Vertices, int[] Numbers)[places.Length];

        // The values of a block with one more row on each side.
        (float[] Values, bool[] Known) Around(int block)
        {
            var (values, known) = (new float[Wide * Wide * Wide], new bool[Wide * Wide * Wide]);
            for (var dz = -1; dz <= 1; dz++)
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (!index.TryGetValue((places[block].X + dx, places[block].Y + dy, places[block].Z + dz), out var other))
                            continue;
                        for (var z = dz < 0 ? -1 : dz * Side; z < (dz < 0 ? 0 : dz > 0 ? Side + 1 : Side); z++)
                            for (var y = dy < 0 ? -1 : dy * Side; y < (dy < 0 ? 0 : dy > 0 ? Side + 1 : Side); y++)
                                for (var x = dx < 0 ? -1 : dx * Side; x < (dx < 0 ? 0 : dx > 0 ? Side + 1 : Side); x++)
                                {
                                    var from = ((z & Side - 1) * Side + (y & Side - 1)) * Side + (x & Side - 1);
                                    (values[At(x, y, z)], known[At(x, y, z)]) = (distances[other][from], weights[other][from] >= least);
                                }
                    }
            return (values, known);
        }

        Parallel.For(0, places.Length, block =>
        {
            var (values, known) = Around(block);
            var (vertices, numbers) = (new List<Vector3>(), new int[Side * Side * Side]);
            var origin = new Vector3(places[block].X, places[block].Y, places[block].Z) * Side;
            for (var i = 0; i < numbers.Length; i++)
            {
                var (x, y, z) = (i % Side, i / Side % Side, i / Side / Side);
                var (sum, crossings, whole) = (Vector3.Zero, 0, true);
                for (var c = 0; c < 8; c++)
                    whole &= known[At(x + (c & 1), y + (c >> 1 & 1), z + (c >> 2))];
                for (var e = 0; whole && e < 12; e++)
                {
                    var (axis, u, v) = (e / 4, e & 1, e >> 1 & 1);
                    var (ax, ay, az) = axis == 0 ? (0, u, v) : axis == 1 ? (u, 0, v) : (u, v, 0);
                    var (bx, by, bz) = (ax + (axis == 0 ? 1 : 0), ay + (axis == 1 ? 1 : 0), az + (axis == 2 ? 1 : 0));
                    var (a, b) = (values[At(x + ax, y + ay, z + az)], values[At(x + bx, y + by, z + bz)]);
                    if (a > 0 == b > 0)
                        continue;
                    sum += Vector3.Lerp(new(ax, ay, az), new(bx, by, bz), a / (a - b));
                    crossings++;
                }
                numbers[i] = crossings == 0 ? -1 : vertices.Count;
                if (crossings > 0)
                    vertices.Add((origin + new Vector3(x, y, z) + sum / crossings) * cell);
            }
            parts[block] = (vertices, numbers);
        });

        var starts = new int[places.Length + 1];
        for (var i = 0; i < places.Length; i++)
            starts[i + 1] = starts[i] + parts[i].Vertices.Count;
        var triangles = new List<int>[places.Length];
        Parallel.For(0, places.Length, block =>
        {
            var (values, known) = Around(block);
            var list = triangles[block] = [];
            int Vertex(int x, int y, int z)
            {
                var (px, py, pz) = places[block];
                var other = block;
                if ((x < 0 || y < 0 || z < 0) && !index.TryGetValue((px + (x >> 3), py + (y >> 3), pz + (z >> 3)), out other))
                    return -1;
                var number = parts[other].Numbers[((z & Side - 1) * Side + (y & Side - 1)) * Side + (x & Side - 1)];
                return number < 0 ? -1 : starts[other] + number;
            }
            void Square(bool flip, int a, int b, int c, int d)
            {
                if (a < 0 || b < 0 || c < 0 || d < 0)
                    return;
                list.AddRange(flip ? [a, c, b, a, d, c] : [a, b, c, a, c, d]);
            }
            for (var z = 0; z < Side; z++)
                for (var y = 0; y < Side; y++)
                    for (var x = 0; x < Side; x++)
                    {
                        if (!known[At(x, y, z)])
                            continue;
                        var here = values[At(x, y, z)] > 0;
                        if (known[At(x + 1, y, z)] && here != values[At(x + 1, y, z)] > 0)
                            Square(here, Vertex(x, y - 1, z - 1), Vertex(x, y, z - 1), Vertex(x, y, z), Vertex(x, y - 1, z));
                        if (known[At(x, y + 1, z)] && here != values[At(x, y + 1, z)] > 0)
                            Square(here, Vertex(x - 1, y, z - 1), Vertex(x - 1, y, z), Vertex(x, y, z), Vertex(x, y, z - 1));
                        if (known[At(x, y, z + 1)] && here != values[At(x, y, z + 1)] > 0)
                            Square(here, Vertex(x - 1, y - 1, z), Vertex(x, y - 1, z), Vertex(x, y, z), Vertex(x - 1, y, z));
                    }
        });
        return Large([.. parts.SelectMany(p => p.Vertices)], [.. triangles.SelectMany(t => t)], 64 * cell * cell);
    }

    /// The same for a whole cube of values that are more than 0 inside. X runs fastest.
    public static (Vector3[] Vertices, int[] Triangles) Surface(float[] field, int count, float cell, Vector3 origin)
    {
        var numbers = new int[field.Length];
        var (vertices, triangles) = (new List<Vector3>(), new List<int>());
        int At(int x, int y, int z) => (z * count + y) * count + x;
        for (var z = 0; z < count - 1; z++)
            for (var y = 0; y < count - 1; y++)
                for (var x = 0; x < count - 1; x++)
                {
                    var (sum, crossings) = (Vector3.Zero, 0);
                    for (var e = 0; e < 12; e++)
                    {
                        var (axis, u, v) = (e / 4, e & 1, e >> 1 & 1);
                        var (ax, ay, az) = axis == 0 ? (0, u, v) : axis == 1 ? (u, 0, v) : (u, v, 0);
                        var (bx, by, bz) = (ax + (axis == 0 ? 1 : 0), ay + (axis == 1 ? 1 : 0), az + (axis == 2 ? 1 : 0));
                        var (a, b) = (field[At(x + ax, y + ay, z + az)], field[At(x + bx, y + by, z + bz)]);
                        if (a > 0 == b > 0)
                            continue;
                        sum += Vector3.Lerp(new(ax, ay, az), new(bx, by, bz), a / (a - b));
                        crossings++;
                    }
                    if (crossings == 0)
                        continue;
                    numbers[At(x, y, z)] = vertices.Count;
                    vertices.Add(origin + (new Vector3(x, y, z) + sum / crossings) * cell);
                }
        void Square(bool flip, int a, int b, int c, int d) =>
            triangles.AddRange(flip ? [numbers[a], numbers[b], numbers[c], numbers[a], numbers[c], numbers[d]] : [numbers[a], numbers[c], numbers[b], numbers[a], numbers[d], numbers[c]]);
        for (var z = 1; z < count - 1; z++)
            for (var y = 1; y < count - 1; y++)
                for (var x = 1; x < count - 1; x++)
                {
                    var here = field[At(x, y, z)] > 0;
                    if (here != field[At(x + 1, y, z)] > 0)
                        Square(here, At(x, y - 1, z - 1), At(x, y, z - 1), At(x, y, z), At(x, y - 1, z));
                    if (here != field[At(x, y + 1, z)] > 0)
                        Square(here, At(x - 1, y, z - 1), At(x - 1, y, z), At(x, y, z), At(x, y, z - 1));
                    if (here != field[At(x, y, z + 1)] > 0)
                        Square(here, At(x - 1, y - 1, z), At(x, y - 1, z), At(x, y, z), At(x - 1, y, z));
                }
        return Large([.. vertices], [.. triangles], 64 * cell * cell);
    }

    /// Leaves out connected pieces with less than this area, and the vertices nothing uses.
    static (Vector3[] Vertices, int[] Triangles) Large(Vector3[] vertices, int[] triangles, float least)
    {
        var parent = Enumerable.Range(0, vertices.Length).ToArray();
        int Root(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        var areas = new float[vertices.Length];
        for (var t = 0; t < triangles.Length; t += 3)
        {
            parent[Root(triangles[t])] = Root(triangles[t + 1]);
            parent[Root(triangles[t])] = Root(triangles[t + 2]);
        }
        for (var t = 0; t < triangles.Length; t += 3)
            areas[Root(triangles[t])] += Vector3.Cross(vertices[triangles[t + 1]] - vertices[triangles[t]], vertices[triangles[t + 2]] - vertices[triangles[t]]).Length() / 2;
        var (kept, numbers, corners) = (new List<Vector3>(), new int[vertices.Length], new List<int>(triangles.Length));
        for (var t = 0; t < triangles.Length; t++)
        {
            var v = triangles[t];
            if (areas[Root(v)] < least)
                continue;
            if (numbers[v] == 0)
            {
                kept.Add(vertices[v]);
                numbers[v] = kept.Count;
            }
            corners.Add(numbers[v] - 1);
        }
        return ([.. kept], [.. corners]);
    }
}
