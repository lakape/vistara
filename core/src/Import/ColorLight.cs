using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// The light in the rooms when they were scanned.
    ///
    /// The photos show how bright every surface is, and each surface lights the others. So the light that arrives at a point is
    /// known except for what comes straight from lamps and windows, which are too bright for the photos. Their strength is chosen
    /// so that each wall, floor and ceiling has one colour once the light is taken out. If the sun shone in, it is one more light.
    sealed class ColorLight
    {
        const int Rays = 96, PerPatch = 10;

        sealed class Lamp
        {
            public Vector3 Position;
            public float Radius;
            public bool Flat;
            public Vector3 Power;
        }

        readonly ColorSurfaces surfaces;
        readonly IReadOnlyList<ColorView> views;
        readonly ParallelOptions parallel;
        readonly List<Lamp> lamps = new List<Lamp>();
        /// Light from the upper and the lower half of each window, in cd/m².
        readonly Vector3[] sky, ground;
        /// How bright each patch is, in cd/m².
        readonly Vector3[] radiance;
        readonly float[] seen;
        /// Patches that are too bright in most of the photos that show them.
        readonly bool[] clipped;
        /// Light other surfaces throw on each patch, divided by pi.
        Vector3[] reflected = Array.Empty<Vector3>();
        readonly bool[] glows;
        /// Patches with the end of a shadow of the sun, and what comes to each from others in the sun.
        bool[] border;
        readonly Vector3[] bounce;
        readonly Vector3[] directions = Hemisphere(Rays);

        public ColorLight(ColorSurfaces surfaces, IReadOnlyList<ColorView> views, ParallelOptions parallel, Action<double> progress)
        {
            (this.surfaces, this.views, this.parallel) = (surfaces, views, parallel);
            var n = surfaces.Position.Count;
            (radiance, seen, glows, clipped, border, bounce) = (new Vector3[n], new float[n], new bool[n], new bool[n], new bool[n], new Vector3[n]);
            (sky, ground) = (new Vector3[surfaces.Windows.Count], new Vector3[surfaces.Windows.Count]);
            Balance();
            progress(0.2);
            ColorAlignment.Run(surfaces, views, parallel);
            Balance();
            progress(0.4);
            FindLamps();
            progress(0.5);
            Fit();
            progress(1);
        }

        // Photos

        /// Finds one factor per photo so that they agree about the brightness and colour of what they share.
        void Balance()
        {
            var n = radiance.Length;
            var from = new int[n * PerPatch];
            var score = new float[n * PerPatch];
            var log = new Vector3[n * PerPatch];
            // How many photos know the patch, minus those in which it is too bright.
            var balance = new int[n];
            for (var v = 0; v < views.Count; v++)
            {
                var view = views[v];
                Parallel.For(0, n, parallel, p =>
                {
                    var s = view.Score(surfaces.Position[p], surfaces.Normal[p], out var x, out var y);
                    // Close to an edge the colour may belong to something else.
                    if (s <= 0.005f)
                        return;
                    var clear = view.Small(x, y, out var color);
                    balance[p] += clear ? 1 : -1;
                    if (!clear || Math.Max(color.X, Math.Max(color.Y, color.Z)) < 0.003f)
                        return;
                    var worst = p * PerPatch;
                    for (var k = worst + 1; k < (p + 1) * PerPatch; k++)
                        if (score[k] < score[worst])
                            worst = k;
                    if (s > score[worst])
                        (from[worst], score[worst], log[worst]) = (v, s, ColorSpace.Log(color));
                });
            }

            var gain = views.Select(v => ColorSpace.Log(v.Gain)).ToArray();
            var prior = views.Select(v => ColorSpace.Log(v.Prior)).ToArray();
            var known = views.Select(v => v.Frame.Exposure > 0 && v.Frame.Iso > 0 ? 0.03 : 0.0005).ToArray();
            var mean = new Vector3[n];
            for (var round = 0; round < 8; round++)
            {
                // The brightness of the patches is left out of the equations: it is the average of what the photos say.
                var a = new double[views.Count, views.Count + 3];
                Span<int> photo = stackalloc int[PerPatch];
                Span<double> weights = stackalloc double[PerPatch];
                for (var p = 0; p < n; p++)
                {
                    double all = 0, x = 0, y = 0, z = 0;
                    var used = 0;
                    for (var k = p * PerPatch; k < (p + 1) * PerPatch; k++)
                    {
                        if (score[k] <= 0)
                            continue;
                        // Something shiny or in shadow differs a lot and loses its weight.
                        var w = score[k] / (round == 0 ? 1 : 1 + (log[k] + gain[from[k]] - mean[p]).LengthSquared() / 0.02);
                        (photo[used], weights[used], all) = (k, w, all + w);
                        (x, y, z, used) = (x + w * log[k].X, y + w * log[k].Y, z + w * log[k].Z, used + 1);
                    }
                    for (var i = 0; i < used; i++)
                    {
                        var (v, w, value) = (from[photo[i]], weights[i], log[photo[i]]);
                        a[v, v] += w;
                        for (var j = 0; j < used; j++)
                            a[v, from[photo[j]]] -= w * weights[j] / all;
                        a[v, views.Count] += w * (x / all - value.X);
                        a[v, views.Count + 1] += w * (y / all - value.Y);
                        a[v, views.Count + 2] += w * (z / all - value.Z);
                    }
                }
                for (var v = 0; v < views.Count; v++)
                {
                    var trust = known[v] * a[v, v] + 0.001;
                    a[v, v] += trust;
                    a[v, views.Count] += trust * prior[v].X;
                    a[v, views.Count + 1] += trust * prior[v].Y;
                    a[v, views.Count + 2] += trust * prior[v].Z;
                }
                Eliminate(a);
                for (var v = 0; v < views.Count; v++)
                    gain[v] = new Vector3((float)a[v, views.Count], (float)a[v, views.Count + 1], (float)a[v, views.Count + 2]);
                Parallel.For(0, n, parallel, p =>
                {
                    var (sum, weight) = (Vector3.Zero, 0f);
                    for (var k = p * PerPatch; k < (p + 1) * PerPatch; k++)
                        if (score[k] > 0)
                        {
                            var value = log[k] + gain[from[k]];
                            var w = score[k] / (round == 0 ? 1 : 1 + (value - mean[p]).LengthSquared() / 0.02f);
                            (sum, weight) = (sum + w * value, weight + w);
                        }
                    if (weight > 0)
                        mean[p] = sum / weight;
                });
            }
            for (var v = 0; v < views.Count; v++)
                views[v].Gain = ColorSpace.Exp(gain[v]);
            for (var p = 0; p < n; p++)
            {
                seen[p] = 0;
                clipped[p] = balance[p] < 0;
                for (var k = p * PerPatch; k < (p + 1) * PerPatch; k++)
                    seen[p] += score[k];
                if (seen[p] > 0)
                    radiance[p] = ColorSpace.Exp(mean[p]);
            }
        }

        /// Solves a symmetric system. The right sides stand behind the matrix and become the solutions.
        static void Eliminate(double[,] a)
        {
            int rows = a.GetLength(0), columns = a.GetLength(1);
            for (var k = 0; k < rows; k++)
                for (var r = k + 1; r < rows; r++)
                    if (a[r, k] / a[k, k] is var part && part != 0)
                        for (var c = k; c < columns; c++)
                            a[r, c] -= part * a[k, c];
            for (var k = rows - 1; k >= 0; k--)
                for (var c = rows; c < columns; c++)
                {
                    for (var r = k + 1; r < rows; r++)
                        a[k, c] -= a[k, r] * a[r, c];
                    a[k, c] /= a[k, k];
                }
        }

        // Lamps

        /// A lamp is a small thing that is too bright in every photo that shows it.
        void FindLamps()
        {
            const float size = 0.1f;
            var cells = new Dictionary<(int, int, int), (Vector3 Sum, Vector3 Squares, Vector3 Products, int Count, HashSet<int> Views)>();
            for (var v = 0; v < views.Count; v++)
                for (var i = 0; i < views[v].SmallCount; i++)
                {
                    if (!views[v].IsClipped(i))
                        continue;
                    var point = views[v].Point(i, out var known);
                    if (!known || !surfaces.InRoom(point) || surfaces.InWindow(point, 0.2f))
                        continue;
                    var key = ((int)MathF.Floor(point.X / size), (int)MathF.Floor(point.Y / size), (int)MathF.Floor(point.Z / size));
                    if (!cells.TryGetValue(key, out var cell))
                        cell = (Vector3.Zero, Vector3.Zero, Vector3.Zero, 0, new HashSet<int>());
                    cell.Views.Add(v);
                    cells[key] = (cell.Sum + point, cell.Squares + point * point, cell.Products + point * new Vector3(point.Y, point.Z, point.X), cell.Count + 1, cell.Views);
                }

            var found = new List<(Vector3 Position, Vector3 Squares, Vector3 Products, int Count, bool Flat)>();
            foreach (var cell in cells.Values)
            {
                if (cell.Views.Count < 2)
                    continue;
                var point = cell.Sum / cell.Count;
                int bright = 0, dark = 0;
                foreach (var view in views)
                    if (view.Project(point, out var x, out var y, out var distance) && view.Sees(point, x, y, distance, 1) > 0)
                    {
                        if (view.Small(x, y, out _))
                            dark++;
                        else
                            bright++;
                    }
                if (bright < 4 * dark)
                    continue;
                var side = surfaces.Sides.FirstOrDefault(s => Math.Abs(Vector3.Dot(point - s.Origin, s.Normal)) < 0.06f && Vector3.Dot(point - s.Origin, s.U) is var u && u > 0 && u < s.Width && Vector3.Dot(point - s.Origin, s.V) is var w && w > 0 && w < s.Height);
                // Bright spots on walls and floor are lit, not lamps.
                if (side == null || side.IsCeiling)
                    found.Add((point, cell.Squares, cell.Products, cell.Count, side != null));
            }
            while (found.Count > 0)
            {
                var group = new List<(Vector3 Position, Vector3 Squares, Vector3 Products, int Count, bool Flat)> { found[0] };
                found.RemoveAt(0);
                for (var i = 0; i < group.Count; i++)
                    for (var j = found.Count - 1; j >= 0; j--)
                        if ((found[j].Position - group[i].Position).Length() < 0.22f)
                        {
                            group.Add(found[j]);
                            found.RemoveAt(j);
                        }
                if (group.Any(g => !g.Flat))
                    group.RemoveAll(g => g.Flat);
                Vector3 low = group[0].Position, high = low, sum = Vector3.Zero, squares = Vector3.Zero, products = Vector3.Zero;
                var count = 0;
                foreach (var (position, square, product, times, _) in group)
                {
                    (low, high) = (Vector3.Min(low, position), Vector3.Max(high, position));
                    (sum, squares, products, count) = (sum + times * position, squares + square, products + product, count + times);
                }
                var extent = high - low;
                var hangs = surfaces.Sides.Any(c => c.IsCeiling && c.Origin.Y > low.Y && c.Origin.Y - low.Y < 1);
                if (!hangs && !IsRound(sum / count, squares / count, products / count))
                    continue;
                if (count >= 6 && extent.Length() < 1.5f)
                    lamps.Add(new Lamp { Flat = group[0].Flat, Position = (low + high + sum / count) / 3, Radius = Math.Max(0.05f, Math.Min(0.4f, (extent.X + extent.Y + extent.Z) / 6 + 0.02f)) });
            }
            // A bright spot on the ceiling belongs to the lamp below it.
            lamps.RemoveAll(l => l.Flat && lamps.Any(o => !o.Flat && (o.Position - l.Position).Length() < 1.2f));
            for (var p = 0; p < glows.Length; p++)
                glows[p] = surfaces.Side[p] < 0 && lamps.Any(l => (surfaces.Position[p] - l.Position).Length() < l.Radius + 0.12f);
        }

        /// A table or its leg in the sun is as bright as a lamp, but the bright points lie in a plane or a line. Only under the ceiling
        /// lamps have such shapes too. From the mean of the points, of their squares
        /// and of xy, yz and zx.
        static bool IsRound(Vector3 mean, Vector3 squares, Vector3 products)
        {
            Vector3 d = squares - mean * mean, o = products - mean * new Vector3(mean.Y, mean.Z, mean.X);
            // The 3 spreads along the axes of the cloud are the eigenvalues of its covariance.
            double q = (d.X + d.Y + d.Z) / 3, a = d.X - q, b = d.Y - q, c = d.Z - q;
            var p = Math.Sqrt((a * a + b * b + c * c + 2 * (o.X * o.X + o.Y * o.Y + o.Z * o.Z)) / 6);
            if (p < 1e-9)
                return true;
            var det = (a * (b * c - o.Y * o.Y) - o.X * (o.X * c - o.Y * o.Z) + o.Z * (o.X * o.Y - b * o.Z)) / (2 * p * p * p);
            var turn = Math.Acos(Math.Max(-1, Math.Min(1, det))) / 3;
            double most = q + 2 * p * Math.Cos(turn), least = q + 2 * p * Math.Cos(turn + 2 * Math.PI / 3);
            return Math.Sqrt(Math.Max(0, least)) > 0.35 * Math.Sqrt(most);
        }

        // Light

        /// Evenly spread over the half sphere above z, more where the light counts more.
        static Vector3[] Hemisphere(int count)
        {
            var result = new Vector3[count];
            for (var i = 0; i < count; i++)
            {
                float r = MathF.Sqrt((i + 0.5f) / count), a = i * 2.399963f;
                result[i] = new Vector3(r * MathF.Cos(a), r * MathF.Sin(a), MathF.Sqrt(1 - r * r));
            }
            return result;
        }

        static Vector3 Lift(Vector3 point, Vector3 normal) => point + 0.012f * normal;

        /// What each direction meets: a patch, -1 - window, or int.MinValue for nothing.
        void Look(Vector3 point, Vector3 normal, Span<int> hits)
        {
            var side = Vector3.Normalize(Vector3.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal));
            var other = Vector3.Cross(normal, side);
            point = Lift(point, normal);
            for (var i = 0; i < Rays; i++)
            {
                var d = directions[i].X * side + directions[i].Y * other + directions[i].Z * normal;
                var hit = surfaces.World.Trace(point, d, 60, out var t);
                hits[i] = hit < 0 ? int.MinValue : surfaces.PatchOf(hit, point + t * d);
            }
        }

        Vector3 Reflected(ReadOnlySpan<int> hits)
        {
            var (sum, count) = (Vector3.Zero, 0);
            foreach (var hit in hits)
            {
                if (hit == int.MinValue)
                    continue;
                count++;
                if (hit >= 0 && !glows[hit])
                    sum += radiance[hit];
            }
            return count == 0 ? Vector3.Zero : sum / count;
        }

        /// The upper and the lower half of each window, the lamps, and the sun if it shone in.
        int Sources => 2 * surfaces.Windows.Count + lamps.Count + (Sun == null ? 0 : 1);

        Vector3 Power(int source) => source < 2 * sky.Length ? source % 2 == 0 ? sky[source / 2] : ground[source / 2] : source < 2 * sky.Length + lamps.Count ? lamps[source - 2 * sky.Length].Power : Sun!.Power;

        /// What a source of strength 1 adds at a point, divided by pi. The sun is left out, because its shadows have hard edges.
        void Direct(Vector3 point, Vector3 normal, Span<float> parts)
        {
            const int grid = 5;
            parts.Clear();
            point = Lift(point, normal);
            for (var i = 0; i < surfaces.Windows.Count; i++)
            {
                var w = surfaces.Windows[i];
                var middle = w.At(w.Width / 2, w.Height / 2) - point;
                if (Vector3.Dot(middle, w.Normal) > 0 || w.Width * w.Height / middle.LengthSquared() < 0.004f)
                    continue;
                for (var k = 0; k < grid * grid; k++)
                {
                    // Every other point first: a window hidden from all of them is not looked at further.
                    var m = k * 2 % (grid * grid);
                    if (k == grid * grid / 2 + 1 && parts[2 * i] == 0 && parts[2 * i + 1] == 0)
                        break;
                    var to = w.At((m % grid + 0.5f) / grid * w.Width, (m / grid + 0.5f) / grid * w.Height) - point;
                    var length = to.Length();
                    to /= length;
                    float here = Vector3.Dot(to, normal), there = -Vector3.Dot(to, w.Normal);
                    if (here <= 0 || there <= 0 || surfaces.World.Trace(point, to, length - 0.03f, out _) >= 0)
                        continue;
                    parts[2 * i + (to.Y > 0 ? 0 : 1)] += here * there / (length * length) * w.Width * w.Height / (grid * grid) / MathF.PI;
                }
            }
            for (var i = 0; i < lamps.Count; i++)
            {
                var lamp = lamps[i];
                var middle = lamp.Position - point;
                var away = middle.Length();
                if (away > 12 || away < lamp.Radius + 0.02f)
                    continue;
                var toward = middle / away;
                if (Vector3.Dot(toward, normal) < -0.2f)
                    continue;
                var side = Vector3.Normalize(Vector3.Cross(Math.Abs(toward.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, toward));
                var other = Vector3.Cross(toward, side);
                const int count = 12;
                for (var k = 0; k < count; k++)
                {
                    float r = lamp.Radius * MathF.Sqrt((k + 0.5f) / count), a = k * 2.399963f;
                    var to = middle + r * MathF.Cos(a) * side + r * MathF.Sin(a) * other;
                    var length = to.Length();
                    to /= length;
                    var here = Vector3.Dot(to, normal);
                    if (here > 0 && surfaces.World.Trace(point, to, length - lamp.Radius - 0.12f, out _) < 0)
                        parts[2 * sky.Length + i] += here / (length * length) / MathF.PI / count;
                }
            }
        }

        /// Null if it did not shine into the rooms. At does not include it.
        public ColorSun? Sun { get; private set; }

        /// Light that arrives at a point, divided by pi: a surface of colour c there looks like c times this.
        public Vector3 At(Vector3 point, Vector3 normal)
        {
            Span<int> hits = stackalloc int[Rays];
            Span<float> parts = stackalloc float[Sources];
            Direct(point, normal, parts);
            // What other surfaces give back changes slowly, so on the sides of a room the patches know it well enough.
            var side = surfaces.SideAt(point, normal);
            Vector3 sum;
            if (side != null)
                sum = side.Between(reflected, side.First, point);
            else
            {
                Look(point, normal, hits);
                sum = Reflected(hits);
            }
            for (var i = 0; i < parts.Length; i++)
                sum += parts[i] * Power(i);
            return side == null ? sum : sum * ColorSpace.Exp(side.Between(side.Rest, 0, point));
        }

        void Fit()
        {
            var n = radiance.Length;
            var hits = new int[n * Rays];
            var without = Sources;
            var parts = new float[n * Sources];
            Parallel.For(0, n, parallel, p =>
            {
                Look(surfaces.Position[p], surfaces.Normal[p], hits.AsSpan(p * Rays, Rays));
                Direct(surfaces.Position[p], surfaces.Normal[p], parts.AsSpan(p * without, without));
            });
            var usual = Median(Enumerable.Range(0, n).Where(p => seen[p] > 0).Select(p => radiance[p]));
            for (var p = 0; p < n; p++)
                if (seen[p] <= 0)
                    radiance[p] = usual / 2;

            var arrives = new Vector3[n];
            reflected = new Vector3[n];
            Rounds();
            var level = Enumerable.Range(0, n).Select(p => Level(p, arrives)).ToArray();
            Sun = ColorSun.Find(surfaces, level.Select(Bright).ToArray(), parallel);
            if (Sun != null)
            {
                var (more, share) = (new float[n * Sources], new float[n]);
                Parallel.For(0, n, parallel, p =>
                {
                    parts.AsSpan(p * without, without).CopyTo(more.AsSpan(p * Sources));
                    share[p] = Sun.Share(surfaces.Position[p], surfaces.Normal[p]);
                    more[p * Sources + without] = Sun.Facing(surfaces.Normal[p]) * share[p];
                });
                parts = more;
                border = share.Select(s => s > 0 && s < 1).ToArray();
                // In most photos the lit patches are too bright to be known. Then the usual strength is only a first guess.
                var lit = Enumerable.Range(0, n).Where(p => share[p] >= 1).ToArray();
                var strength = lit.Where(p => seen[p] > 0 && level[p] > Much).Select(p => Vector3.Max((radiance[p] / Albedo(p) - arrives[p]) / parts[p * Sources + without], Vector3.Zero)).ToArray();
                Sun.Power = strength.Length < Math.Max(5, lit.Length / 4) ? UsualSun : Median(strength);
                Rounds();
                // From here on what no photo shows is as bright as the sun makes it.
                for (var p = 0; p < n; p++)
                {
                    reflected[p] += bounce[p] * Sun.Power;
                    if (seen[p] <= 0)
                        radiance[p] += Albedo(p) * parts[p * Sources + without] * Sun.Power;
                }
            }
            foreach (var side in surfaces.Sides)
                FindRest(side, arrives);

            void Rounds()
            {
                for (var round = 0; round < 3; round++)
                    Round();
            }

            void Round()
            {
                Parallel.For(0, n, parallel, p =>
                {
                    reflected[p] = Reflected(hits.AsSpan(p * Rays, Rays));
                    if (Sun != null)
                        bounce[p] = Bounce(hits.AsSpan(p * Rays, Rays), parts);
                });
                Solve(parts);
                Parallel.For(0, n, parallel, p =>
                {
                    arrives[p] = reflected[p];
                    for (var i = 0; i < Sources; i++)
                        arrives[p] += parts[p * Sources + i] * Power(i);
                    if (Sun != null)
                        arrives[p] += bounce[p] * Sun.Power;
                });
                // What no photo shows gets the colour of its side, or grey.
                for (var p = 0; p < n; p++)
                    if (seen[p] <= 0)
                        radiance[p] = Albedo(p) * (Sun == null ? arrives[p] : arrives[p] - parts[p * Sources + without] * Sun.Power);
            }
        }

        Vector3 Albedo(int p) => surfaces.Side[p] >= 0 && surfaces.Sides[surfaces.Side[p]].Albedo != Vector3.Zero ? surfaces.Sides[surfaces.Side[p]].Albedo : new Vector3(0.4f);

        /// Light that a sun of strength 1 throws on a patch from those that no photo can show, divided by pi. A patch of sun on the
        /// floor lights the whole ceiling, and that tells how strong the sun is.
        Vector3 Bounce(ReadOnlySpan<int> hits, float[] parts)
        {
            var (sum, count) = (Vector3.Zero, 0);
            foreach (var hit in hits)
            {
                if (hit == int.MinValue)
                    continue;
                count++;
                if (hit >= 0 && seen[hit] <= 0)
                    sum += Albedo(hit) * parts[(hit + 1) * Sources - 1];
            }
            return count == 0 ? Vector3.Zero : sum / count;
        }

        /// 40,000 lux behind glass, a little yellow.
        static readonly Vector3 UsualSun = 40_000 / MathF.PI * ColorSpace.OfKelvin(5200);
        /// So many times brighter than the light explains is not a mistake any more.
        const float Much = 2.5f;

        /// How many times brighter a patch is than the light that is known explains. 0 if nobody knows.
        float Level(int p, Vector3[] arrives)
        {
            if (clipped[p])
                return float.PositiveInfinity;
            if (seen[p] <= 0.05f || glows[p])
                return 0;
            var light = ColorSpace.Luminance(arrives[p]) + 1e-3f;
            var own = ColorSpace.Luminance(radiance[p]);
            // The colour of furniture is not known, but nothing is brighter than white.
            return own / light / (surfaces.Side[p] >= 0 ? ColorSpace.Luminance(surfaces.Sides[surfaces.Side[p]].Albedo) : 0.5f);
        }

        static int Bright(float level) => level > Much ? 1 : level > 0 && level < 1.6f ? -1 : 0;

        bool Fits(int p) => seen[p] > 0.1f && !border[p] && surfaces.Side[p] >= 0 && Held(surfaces.Sides[surfaces.Side[p]], p);

        static bool Held(ColorSurface s, int p) => s.Holds(((p - s.First) % s.Columns + 0.5f) * s.Width / s.Columns, ((p - s.First) / s.Columns + 0.5f) * s.Height / s.Rows);

        /// Least squares for 1 / albedo of each side and the strength of each source, in 3 channels:
        /// brightness / albedo - sources = reflected light. Patches of another colour, such as pictures, lose their weight.
        void Solve(float[] parts)
        {
            int sides = surfaces.Sides.Count, unknowns = sides + Sources, size = 3 * unknowns;
            var fitting = Enumerable.Range(0, radiance.Length).Where(Fits).ToArray();
            var x = new double[size];
            var perSide = new int[sides];
            foreach (var p in fitting)
                perSide[surfaces.Side[p]]++;
            for (var s = 0; s < sides; s++)
                for (var c = 0; c < 3; c++)
                    x[3 * s + c] = 1 / Usual(surfaces.Sides[s]);
            for (var c = 0; Sun != null && c < 3; c++)
                x[size - 3 + c] = Channel(Sun.Power, c);
            var spread = 0.5;
            var level = new double[3];
            var sun = Sun == null ? -1 : Sources - 1;
            double Part(int p, int i, int c) => parts[p * (unknowns - sides) + i] + (i == sun ? Channel(bounce[p], c) : 0);
            for (var round = 0; round < 25; round++)
            {
                var a = new double[size, size];
                var b = new double[size];
                foreach (var p in fitting)
                {
                    var s = surfaces.Side[p];
                    double off = 0;
                    for (var c = 0; c < 3; c++)
                    {
                        double light = Channel(reflected[p], c);
                        for (var i = 0; i < Sources; i++)
                            light += Part(p, i, c) * x[3 * (sides + i) + c];
                        level[c] = Math.Max(1e-3, (Channel(radiance[p], c) * x[3 * s + c] + light) / 2);
                        off += Math.Pow((Channel(radiance[p], c) * x[3 * s + c] - light) / level[c], 2);
                    }
                    var trust = 1 / Math.Pow(1 + off / (3 * spread * spread), 2) * Math.Min(1, 300.0 / perSide[s]);
                    for (var c = 0; c < 3; c++)
                    {
                        var weight = trust / (level[c] * level[c]);
                        double own = Channel(radiance[p], c);
                        int row = 3 * s + c;
                        a[row, row] += weight * own * own;
                        b[row] += weight * own * Channel(reflected[p], c);
                        for (var i = 0; i < Sources; i++)
                        {
                            var part = Part(p, i, c);
                            if (part == 0)
                                continue;
                            var column = 3 * (sides + i) + c;
                            a[row, column] -= weight * own * part;
                            a[column, row] -= weight * own * part;
                            b[column] -= weight * part * Channel(reflected[p], c);
                            for (var j = 0; j < Sources; j++)
                                a[column, 3 * (sides + j) + c] += weight * part * Part(p, j, c);
                        }
                    }
                }
                // Where the photos leave it open: ceilings are nearly white, walls rarely dark, and paint is closer to grey than light is.
                for (var s = 0; s < sides; s++)
                {
                    var side = surfaces.Sides[s];
                    var usual = 1 / Usual(side);
                    var (plain, grey) = side.IsCeiling ? (0.1, 9.0) : side.IsFloor ? (0.003, 0.03) : (0.012, 0.2);
                    for (var c = 0; c < 3; c++)
                    {
                        a[3 * s + c, 3 * s + c] += plain / (usual * usual);
                        b[3 * s + c] += plain / usual;
                        Bind(3 * s + c, 3 * s + (c + 1) % 3, grey / (usual * usual));
                    }
                }
                for (var i = 0; i < Sources; i++)
                    for (var c = 0; c < 3; c++)
                        a[3 * (sides + i) + c, 3 * (sides + i) + c] += 1e-9;
                for (var c = 0; Sun != null && c < 3; c++)
                {
                    var usual = Math.Max(1, Channel(Sun.Power, c));
                    a[size - 3 + c, size - 3 + c] += 3 / (usual * usual);
                    b[size - 3 + c] += 3 / usual;
                }

                void Bind(int i, int j, double weight)
                {
                    a[i, i] += weight;
                    a[j, j] += weight;
                    a[i, j] -= weight;
                    a[j, i] -= weight;
                }

                // Nothing takes light away, and no surface reflects more than it gets.
                for (var sweep = 0; sweep < 300; sweep++)
                    for (var i = 0; i < size; i++)
                    {
                        var rest = b[i];
                        for (var j = 0; j < size; j++)
                            if (j != i)
                                rest -= a[i, j] * x[j];
                        x[i] = Math.Max(i < 3 * sides ? 1.05 : 0, rest / a[i, i]);
                    }
                spread = Math.Max(0.08, spread * 0.8);
                parallel.CancellationToken.ThrowIfCancellationRequested();
            }
            for (var s = 0; s < sides; s++)
                surfaces.Sides[s].Albedo = new Vector3((float)(1 / x[3 * s]), (float)(1 / x[3 * s + 1]), (float)(1 / x[3 * s + 2]));
            for (var i = 0; i < Sources; i++)
            {
                var j = 3 * (sides + i);
                var power = new Vector3((float)x[j], (float)x[j + 1], (float)x[j + 2]);
                if (i >= 2 * sky.Length + lamps.Count)
                    Sun!.Power = power;
                else if (i >= 2 * sky.Length)
                    lamps[i - 2 * sky.Length].Power = power;
                else if (i % 2 == 0)
                    sky[i / 2] = power;
                else
                    ground[i / 2] = power;
            }
        }

        static double Usual(ColorSurface side) => side.IsCeiling ? 0.82 : side.IsFloor ? 0.4 : 0.7;

        static float Channel(Vector3 v, int c) => c == 0 ? v.X : c == 1 ? v.Y : v.Z;

        /// What is left of the light on a side after the fit, wherever it changes slowly and has the main colour.
        void FindRest(ColorSurface side, Vector3[] arrives)
        {
            var count = side.Columns * side.Rows;
            var ratio = new Vector3?[count];
            for (var i = 0; i < count; i++)
                if (Fits(side.First + i))
                    ratio[i] = ColorSpace.Log(radiance[side.First + i]) - ColorSpace.Log(arrives[side.First + i]);
            var main = ColorSpace.Log(side.Albedo);
            for (var round = 0; round < 3; round++)
                main = Median(ratio.Where(r => r != null && Close(r.Value - main, round == 0 ? 2 : 1)).Select(r => r!.Value).DefaultIfEmpty(main));
            const float reach = 0.35f;
            side.Rest = new Vector3[count];
            float du = side.Width / side.Columns, dv = side.Height / side.Rows;
            int ru = (int)(2 * reach / du) + 1, rv = (int)(2 * reach / dv) + 1;
            Parallel.For(0, count, parallel, i =>
            {
                var (sum, weight) = (Vector3.Zero, 1f);
                for (var y = Math.Max(0, i / side.Columns - rv); y <= Math.Min(side.Rows - 1, i / side.Columns + rv); y++)
                    for (var x = Math.Max(0, i % side.Columns - ru); x <= Math.Min(side.Columns - 1, i % side.Columns + ru); x++)
                    {
                        if (!(ratio[y * side.Columns + x] is { } r) || !Close(r - main, 1))
                            continue;
                        float a = (x - i % side.Columns) * du, b = (y - i / side.Columns) * dv;
                        var w = MathF.Exp(-(a * a + b * b) / (2 * reach * reach));
                        (sum, weight) = (sum + w * (r - main), weight + w);
                    }
                side.Rest[i] = sum / weight;
            });
            side.Albedo = ColorSpace.Exp(main);

            static bool Close(Vector3 off, float times)
            {
                var level = (off.X + off.Y + off.Z) / 3;
                return Math.Abs(level) < 0.25f * times && (off - new Vector3(level)).Length() < 0.1f * times;
            }
        }

        static Vector3 Median(IEnumerable<Vector3> values)
        {
            var all = values.ToArray();
            if (all.Length == 0)
                return new Vector3(50);
            float Middle(Func<Vector3, float> of)
            {
                var one = all.Select(of).ToArray();
                Array.Sort(one);
                return one[one.Length / 2];
            }
            return new Vector3(Middle(v => v.X), Middle(v => v.Y), Middle(v => v.Z));
        }

        /// The light all rooms have on average, to show the scan with its light.
        public Vector3 Average()
        {
            var all = Enumerable.Range(0, radiance.Length).Where(Fits).Select(p => radiance[p] / surfaces.Sides[surfaces.Side[p]].Albedo);
            return Median(all);
        }

        public IReadOnlyList<Light> Lights(Scan scan) => lamps.Where(l => ColorSpace.Luminance(l.Power) > 0.5f).Select(l => new Light
        {
            Id = Part.NewId(),
            Position = new Vec3(l.Position.X, l.Position.Y, l.Position.Z),
            Lumen = Math.Round(Math.Min(20000, ColorSpace.Luminance(l.Power) * 4 * Math.PI)),
            Kelvin = ColorSpace.ToKelvin(l.Power),
        }).ToArray();

        public IReadOnlyList<WindowLight> WindowLights(IReadOnlyList<Room> rooms) => surfaces.Windows.Select((w, i) =>
        {
            var light = (sky[i] + ground[i]) / 2;
            return new WindowLight(rooms[w.Room].Id, w.Wall, w.Opening, Math.Round(Math.PI * ColorSpace.Luminance(light)), ColorSpace.ToKelvin(light));
        }).ToArray();
    }
}
