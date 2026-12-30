using System.Globalization;
using System.Text;

namespace Vistara.Photos;

/// Moves the photos to where what they share fits best, but not far from where the phone was sure to be. COLMAP forgets the phone:
/// photos of a white wall share a dozen points with others, and those alone pull such a photo away by 10 % of the distance.
/// A bundle adjustment with the places of the phone as priors, solved with conjugate gradients on the cameras.
sealed class PoseFit
{
    /// How sure the phone is of its place in metres and of its direction in radians.
    const double Place = 0.02, Turn = 0.4 * Math.PI / 180;
    /// Pixels up to which a point counts fully.
    const double Fair = 2;

    sealed record Eye(int Id, int Camera, string Name, double[] Lens, double[] Noted)
    {
        /// A rotation in 9 numbers, row by row, then the move: from the world into the camera.
        public double[] Pose { get; set; } = [.. Noted];
    }

    readonly record struct Seen(int Eye, int Point, double X, double Y);

    readonly List<Eye> eyes = [];
    readonly List<Seen> seen = [];
    readonly List<double[]> points = [];
    readonly int[] starts;

    /// Reads a model as COLMAP writes it. Noted is the pose of the phone for each photo, in the lines of images.txt.
    PoseFit(string folder, string noted)
    {
        BinaryReader Open(string name) => new(new MemoryStream(File.ReadAllBytes(Path.Combine(folder, name))));
        var lenses = new Dictionary<int, double[]>();
        using (var file = Open("cameras.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                var (id, kind) = (file.ReadInt32(), file.ReadInt32());
                file.ReadUInt64();
                file.ReadUInt64();
                lenses[id] = kind == 1 ? [file.ReadDouble(), file.ReadDouble(), file.ReadDouble(), file.ReadDouble()] : throw new Problem("colmap_failed", "camera");
            }
        var known = new Dictionary<long, int>();
        using (var file = Open("points3D.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                known[file.ReadInt64()] = points.Count;
                points.Add([file.ReadDouble(), file.ReadDouble(), file.ReadDouble()]);
                file.ReadBytes(3);
                file.ReadDouble();
                file.BaseStream.Seek((long)file.ReadUInt64() * 8, SeekOrigin.Current);
            }
        var places = File.ReadLines(noted).Select(l => l.Split(' ')).Where(l => l.Length == 10).ToDictionary(l => l[9], l => Matrix([.. l[1..8].Select(v => double.Parse(v, CultureInfo.InvariantCulture))]));
        using (var file = Open("images.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                var id = file.ReadInt32();
                double[] pose = [.. Enumerable.Range(0, 7).Select(_ => file.ReadDouble())];
                var camera = file.ReadInt32();
                var name = new StringBuilder();
                for (var c = file.ReadByte(); c != 0; c = file.ReadByte())
                    name.Append((char)c);
                for (var k = file.ReadUInt64(); k > 0; k--)
                {
                    var (x, y) = (file.ReadDouble(), file.ReadDouble());
                    if (known.TryGetValue(file.ReadInt64(), out var point))
                        seen.Add(new(eyes.Count, point, x, y));
                }
                eyes.Add(new(id, camera, name.ToString(), lenses[camera], places[name.ToString()]) { Pose = Matrix(pose) });
            }
        seen.Sort((a, b) => a.Point.CompareTo(b.Point));
        starts = new int[points.Count + 1];
        foreach (var s in seen)
            starts[s.Point + 1]++;
        for (var i = 0; i < points.Count; i++)
            starts[i + 1] += starts[i];
    }

    /// Writes the poses as the next model without points, with the cameras of the first.
    public static void Run(string from, string noted, string to)
    {
        var fit = new PoseFit(from, Path.Combine(noted, "images.txt"));
        fit.Solve();
        Directory.CreateDirectory(to);
        if (Path.GetFullPath(to) != Path.GetFullPath(noted))
            File.Copy(Path.Combine(noted, "cameras.txt"), Path.Combine(to, "cameras.txt"), true);
        File.WriteAllText(Path.Combine(to, "points3D.txt"), "");
        File.WriteAllLines(Path.Combine(to, "images.txt"), fit.eyes.OrderBy(e => e.Id).SelectMany(e =>
            new[] { string.Join(' ', new object[] { e.Id }.Concat(Quaternion(e.Pose).Cast<object>()).Append(e.Pose[9]).Append(e.Pose[10]).Append(e.Pose[11]).Append(e.Camera).Append(e.Name).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))), "" }));
    }

    void Solve()
    {
        var (error, damping) = (Error(), 1e-3);
        for (var round = 0; round < 30 && damping < 1e6; round++)
        {
            var (before, places) = (eyes.Select(e => e.Pose).ToArray(), points.Select(p => (double[])p.Clone()).ToArray());
            Improve(damping);
            var now = Error();
            if (now < error)
            {
                var done = error - now < error * 1e-6;
                (error, damping) = (now, damping / 5);
                if (done)
                    return;
                continue;
            }
            damping *= 10;
            for (var i = 0; i < before.Length; i++)
                eyes[i].Pose = before[i];
            for (var i = 0; i < places.Length; i++)
                points[i] = places[i];
        }
    }

    static double[] Into(double[] pose, double[] p) =>
    [
        pose[0] * p[0] + pose[1] * p[1] + pose[2] * p[2] + pose[9],
        pose[3] * p[0] + pose[4] * p[1] + pose[5] * p[2] + pose[10],
        pose[6] * p[0] + pose[7] * p[1] + pose[8] * p[2] + pose[11],
    ];

    /// How far a photo is from where the phone was: a turn and a move in the camera, in units of what is likely.
    static double[] Away(Eye eye)
    {
        var (now, then) = (eye.Pose, eye.Noted);
        // Now times the inverse of then.
        var turn = new double[9];
        for (var i = 0; i < 3; i++)
            for (var k = 0; k < 3; k++)
                turn[i * 3 + k] = now[i * 3] * then[k * 3] + now[i * 3 + 1] * then[k * 3 + 1] + now[i * 3 + 2] * then[k * 3 + 2];
        double[] move = [.. Enumerable.Range(0, 3).Select(i => now[9 + i] - turn[i * 3] * then[9] - turn[i * 3 + 1] * then[10] - turn[i * 3 + 2] * then[11])];
        return [(turn[7] - turn[5]) / 2 / Turn, (turn[2] - turn[6]) / 2 / Turn, (turn[3] - turn[1]) / 2 / Turn, move[0] / Place, move[1] / Place, move[2] / Place];
    }

    double Error() => eyes.Sum(e => Away(e).Sum(v => v * v)) + seen.AsParallel().Sum(s =>
    {
        var (lens, p) = (eyes[s.Eye].Lens, Into(eyes[s.Eye].Pose, points[s.Point]));
        if (p[2] < 0.05)
            return 1e4;
        var (x, y) = (lens[0] * p[0] / p[2] + lens[2] - s.X, lens[1] * p[1] / p[2] + lens[3] - s.Y);
        var r = Math.Sqrt(x * x + y * y);
        return r < Fair ? r * r : 2 * Fair * r - Fair * Fair;
    });

    void Improve(double damping)
    {
        var (n, m) = (eyes.Count, points.Count);
        // By the 6 numbers of a camera and the 3 of a point: 2 rows for each place in a photo.
        var (toEye, toPoint, off) = (new double[seen.Count][], new double[seen.Count][], new double[seen.Count][]);
        Parallel.For(0, seen.Count, i =>
        {
            var (eye, p) = (eyes[seen[i].Eye], Into(eyes[seen[i].Eye].Pose, points[seen[i].Point]));
            (toEye[i], toPoint[i], off[i]) = (new double[12], new double[6], new double[2]);
            if (p[2] < 0.05)
                return;
            var (fx, fy) = (eye.Lens[0] / p[2], eye.Lens[1] / p[2]);
            var (x, y) = (fx * p[0] + eye.Lens[2] - seen[i].X, fy * p[1] + eye.Lens[3] - seen[i].Y);
            var r = Math.Sqrt(x * x + y * y);
            var w = r < Fair ? 1 : Math.Sqrt(Fair / r);
            double[][] rows = [[fx * w, 0, -fx * w * p[0] / p[2]], [0, fy * w, -fy * w * p[1] / p[2]]];
            for (var k = 0; k < 2; k++)
            {
                var d = rows[k];
                (toEye[i][k * 6], toEye[i][k * 6 + 1], toEye[i][k * 6 + 2]) = (d[2] * p[1] - d[1] * p[2], d[0] * p[2] - d[2] * p[0], d[1] * p[0] - d[0] * p[1]);
                (toEye[i][k * 6 + 3], toEye[i][k * 6 + 4], toEye[i][k * 6 + 5]) = (d[0], d[1], d[2]);
                for (var c = 0; c < 3; c++)
                    toPoint[i][k * 3 + c] = d[0] * eye.Pose[c] + d[1] * eye.Pose[3 + c] + d[2] * eye.Pose[6 + c];
            }
            (off[i][0], off[i][1]) = (x * w, y * w);
        });

        var (blocks, right) = (new double[n][], new double[n][]);
        for (var e = 0; e < n; e++)
        {
            (blocks[e], right[e]) = (new double[36], new double[6]);
            var away = Away(eyes[e]);
            for (var c = 0; c < 6; c++)
            {
                var one = 1 / (c < 3 ? Turn : Place);
                blocks[e][c * 7] = one * one;
                right[e][c] = -one * away[c];
            }
        }
        for (var i = 0; i < seen.Count; i++)
        {
            var (j, block, side) = (toEye[i], blocks[seen[i].Eye], right[seen[i].Eye]);
            for (var a = 0; a < 6; a++)
            {
                side[a] -= j[a] * off[i][0] + j[6 + a] * off[i][1];
                for (var b = 0; b < 6; b++)
                    block[a * 6 + b] += j[a] * j[b] + j[6 + a] * j[6 + b];
            }
        }
        for (var e = 0; e < n; e++)
            for (var a = 0; a < 6; a++)
                blocks[e][a * 7] *= 1 + damping;

        // Each point follows its cameras, so it drops out of the equations.
        var (inverse, pull) = (new double[m][], new double[m][]);
        Parallel.For(0, m, p =>
        {
            var (h, g) = (new double[9], new double[3]);
            for (var i = starts[p]; i < starts[p + 1]; i++)
                for (var a = 0; a < 3; a++)
                {
                    g[a] -= toPoint[i][a] * off[i][0] + toPoint[i][3 + a] * off[i][1];
                    for (var b = 0; b < 3; b++)
                        h[a * 3 + b] += toPoint[i][a] * toPoint[i][b] + toPoint[i][3 + a] * toPoint[i][3 + b];
                }
            for (var a = 0; a < 3; a++)
                h[a * 4] = h[a * 4] * (1 + damping) + 1e-6;
            (inverse[p], pull[p]) = (Inverse(h, 3), g);
        });

        // What the cameras say about a point, and what a point says to its cameras.
        double[] Gather(double[][] x, int p)
        {
            var sum = new double[3];
            for (var i = starts[p]; i < starts[p + 1]; i++)
                for (var k = 0; k < 2; k++)
                {
                    var v = 0.0;
                    for (var a = 0; a < 6; a++)
                        v += toEye[i][k * 6 + a] * x[seen[i].Eye][a];
                    for (var c = 0; c < 3; c++)
                        sum[c] += toPoint[i][k * 3 + c] * v;
                }
            return sum;
        }
        void Spread(double[][] into, int p, double[] v)
        {
            for (var i = starts[p]; i < starts[p + 1]; i++)
                for (var k = 0; k < 2; k++)
                {
                    var w = toPoint[i][k * 3] * v[0] + toPoint[i][k * 3 + 1] * v[1] + toPoint[i][k * 3 + 2] * v[2];
                    for (var a = 0; a < 6; a++)
                        into[seen[i].Eye][a] -= toEye[i][k * 6 + a] * w;
                }
        }
        double[][] Times(double[][] x)
        {
            double[][] result = [.. x.Select((v, e) => Multiply(blocks[e], v))];
            var parts = new double[m][];
            Parallel.For(0, m, p => parts[p] = Multiply(inverse[p], Gather(x, p)));
            for (var p = 0; p < m; p++)
                Spread(result, p, parts[p]);
            return result;
        }

        for (var p = 0; p < m; p++)
            Spread(right, p, Multiply(inverse[p], pull[p]));
        double[][] guide = [.. blocks.Select(b => Inverse(b, 6))];
        var change = Enumerable.Range(0, n).Select(_ => new double[6]).ToArray();
        double[][] rest = [.. right.Select(v => (double[])v.Clone())];
        double[][] step = [.. rest.Select((v, e) => Multiply(guide[e], v))];
        var way = step.Select(v => (double[])v.Clone()).ToArray();
        static double Dot(double[][] a, double[][] b) => a.Select((v, e) => v.Zip(b[e], (x, y) => x * y).Sum()).Sum();
        var size = Dot(rest, step);
        var first = size;
        for (var round = 0; round < 200 && size > first * 1e-10; round++)
        {
            var onto = Times(way);
            var by = size / Dot(way, onto);
            for (var e = 0; e < n; e++)
                for (var a = 0; a < 6; a++)
                    (change[e][a], rest[e][a]) = (change[e][a] + by * way[e][a], rest[e][a] - by * onto[e][a]);
            step = [.. rest.Select((v, e) => Multiply(guide[e], v))];
            var next = Dot(rest, step);
            for (var e = 0; e < n; e++)
                for (var a = 0; a < 6; a++)
                    way[e][a] = step[e][a] + next / size * way[e][a];
            size = next;
        }

        Parallel.For(0, m, p =>
        {
            var g = Gather(change, p);
            var move = Multiply(inverse[p], [pull[p][0] - g[0], pull[p][1] - g[1], pull[p][2] - g[2]]);
            for (var c = 0; c < 3; c++)
                points[p][c] += move[c];
        });
        for (var e = 0; e < n; e++)
            eyes[e].Pose = Moved(eyes[e].Pose, change[e]);
    }

    /// Turned and moved in the camera.
    static double[] Moved(double[] pose, double[] by)
    {
        var angle = Math.Sqrt(by[0] * by[0] + by[1] * by[1] + by[2] * by[2]);
        var (s, c) = (angle < 1e-12 ? 1 : Math.Sin(angle) / angle, angle < 1e-12 ? 0.5 : (1 - Math.Cos(angle)) / (angle * angle));
        var (x, y, z) = (by[0], by[1], by[2]);
        double[] turn =
        [
            1 - c * (y * y + z * z), c * x * y - s * z, c * x * z + s * y,
            c * x * y + s * z, 1 - c * (x * x + z * z), c * y * z - s * x,
            c * x * z - s * y, c * y * z + s * x, 1 - c * (x * x + y * y),
        ];
        var result = new double[12];
        for (var i = 0; i < 3; i++)
        {
            for (var k = 0; k < 3; k++)
                result[i * 3 + k] = turn[i * 3] * pose[k] + turn[i * 3 + 1] * pose[3 + k] + turn[i * 3 + 2] * pose[6 + k];
            result[9 + i] = turn[i * 3] * pose[9] + turn[i * 3 + 1] * pose[10] + turn[i * 3 + 2] * pose[11] + by[3 + i];
        }
        return result;
    }

    static double[] Multiply(double[] matrix, double[] v)
    {
        var result = new double[v.Length];
        for (var i = 0; i < v.Length; i++)
            for (var k = 0; k < v.Length; k++)
                result[i] += matrix[i * v.Length + k] * v[k];
        return result;
    }

    /// Of a symmetric matrix that is positive.
    static double[] Inverse(double[] matrix, int n)
    {
        var (a, b) = ((double[])matrix.Clone(), new double[n * n]);
        for (var i = 0; i < n; i++)
            b[i * n + i] = 1;
        for (var i = 0; i < n; i++)
        {
            var pivot = 1 / a[i * n + i];
            for (var k = 0; k < n; k++)
                (a[i * n + k], b[i * n + k]) = (a[i * n + k] * pivot, b[i * n + k] * pivot);
            for (var j = 0; j < n; j++)
            {
                if (j == i)
                    continue;
                var by = a[j * n + i];
                for (var k = 0; k < n; k++)
                    (a[j * n + k], b[j * n + k]) = (a[j * n + k] - by * a[i * n + k], b[j * n + k] - by * b[i * n + k]);
            }
        }
        return b;
    }

    /// From w, x, y, z and the move.
    static double[] Matrix(double[] pose)
    {
        var length = Math.Sqrt(pose[0] * pose[0] + pose[1] * pose[1] + pose[2] * pose[2] + pose[3] * pose[3]);
        var (w, x, y, z) = (pose[0] / length, pose[1] / length, pose[2] / length, pose[3] / length);
        return
        [
            1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y),
            2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x),
            2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y),
            pose[4], pose[5], pose[6],
        ];
    }

    static double[] Quaternion(double[] r)
    {
        double[] squares = [1 + r[0] + r[4] + r[8], 1 + r[0] - r[4] - r[8], 1 - r[0] + r[4] - r[8], 1 - r[0] - r[4] + r[8]];
        var s = 2 * Math.Sqrt(squares.Max());
        return Array.IndexOf(squares, squares.Max()) switch
        {
            0 => [s / 4, (r[7] - r[5]) / s, (r[2] - r[6]) / s, (r[3] - r[1]) / s],
            1 => [(r[7] - r[5]) / s, s / 4, (r[1] + r[3]) / s, (r[2] + r[6]) / s],
            2 => [(r[2] - r[6]) / s, (r[1] + r[3]) / s, s / 4, (r[5] + r[7]) / s],
            _ => [(r[3] - r[1]) / s, (r[2] + r[6]) / s, (r[5] + r[7]) / s, s / 4],
        };
    }
}
