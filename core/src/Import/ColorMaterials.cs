using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace Vistara.Core
{
    /// Finds the material of a wall, floor or ceiling from the parts a photo shows: a colour, or a pattern that can be repeated.
    ///
    /// The material is what covers most of the visible surface. Pictures, switches and rugs differ from it and are left out.
    sealed class ColorMaterials
    {
        /// Metres per pixel to look for the main colour and the pattern, and per side of a cell that is judged as one.
        const float Rough = 0.01f;
        const int Cell = 10;
        const float Texel = 0.002f, Overlap = 0.08f;

        readonly ColorPainter painter;

        public ColorMaterials(ColorPainter painter) => this.painter = painter;

        public sealed class Found
        {
            public Vector3 Color;
            public float Area;
            /// Without a pattern it is paint.
            public Picture? Pattern;
            public Vec2 Size;
            /// Pixels of the pattern until it repeats, 0 if it does not.
            public int PeriodX, PeriodY;
        }

        public Found? Find(ColorSurface side)
        {
            var (map, w, h) = Look(side, 0, 0, side.Width, side.Height, Rough);
            var valid = new bool[w * h];
            for (var i = 0; i < valid.Length; i++)
            {
                float u = (i % w + 0.5f) * side.Width / w, v = side.Height - (i / w + 0.5f) * side.Height / h;
                if (side.IsFloor || side.IsCeiling)
                    v = side.Height - v;
                valid[i] = map[i].W >= 1 && Inside(side, u, v);
            }

            int cw = w / Cell, ch = h / Cell;
            var cells = new (Vector3 Color, float Rough)?[cw * ch];
            for (var i = 0; i < cells.Length; i++)
                cells[i] = Judge(map, valid, w, i % cw * Cell, i / cw * Cell);
            var known = cells.Where(c => c != null).Select(c => c!.Value).ToArray();
            if (known.Length < 3)
                return null;

            var main = Main(known.Select(c => c.Color).ToArray());
            // Boards differ from each other, so an uneven surface may vary more than paint.
            var apart = known.Select(c => (c.Color - main).Length()).Where(d => d < 2 * Alike).OrderBy(d => d).ToArray();
            var limit = Math.Max(Alike, Math.Min(1.6f * Alike, 2.5f * apart[apart.Length / 2]));
            var same = cells.Select(c => c != null && (c.Value.Color - main).Length() < limit).ToArray();
            // Next to something else a cell may show a piece of it.
            bool Calm(int i) => same[i] && Around(i, cw, ch).All(j => cells[j] == null || same[j]);
            var calm = Enumerable.Range(0, cells.Length).Where(Calm).ToArray();
            if (calm.Length < 3)
                calm = Enumerable.Range(0, cells.Length).Where(i => same[i]).ToArray();
            var good = new bool[valid.Length];
            for (var i = 0; i < good.Length; i++)
                good[i] = valid[i] && i % w / Cell < cw && i / w / Cell < ch && same[i / w / Cell * cw + i % w / Cell];
            var colors = new List<Vector3>();
            foreach (var c in calm)
                for (var k = 0; k < Cell * Cell; k++)
                {
                    var i = (c / cw * Cell + k / Cell) * w + c % cw * Cell + k % Cell;
                    if (!valid[i])
                        continue;
                    colors.Add(new Vector3(map[i].X, map[i].Y, map[i].Z));
                }
            var found = new Found { Color = Median(colors), Area = colors.Count * Rough * Rough };
            var rough = calm.Select(i => cells[i]!.Value.Rough).OrderBy(r => r).ToArray();
            // Paint is even everywhere. A joint every 60 cm makes only some cells uneven.
            if (rough[rough.Length / 2] > 1.6f || rough[rough.Length * 9 / 10] > 3)
                AddPattern(found, side, map, good, w, h);
            return found;
        }

        const float Alike = 9;

        static bool Inside(ColorSurface side, float u, float v)
        {
            const float margin = 0.05f;
            return u > margin && v > margin && u < side.Width - margin && v < side.Height - margin
                && side.Holds(u - margin, v) && side.Holds(u + margin, v) && side.Holds(u, v - margin) && side.Holds(u, v + margin);
        }

        /// Part of a side as a picture. Walls start at the upper left corner, floors and ceilings at the lowest x and z.
        (Vector4[] Map, int W, int H) Look(ColorSurface side, float u0, float v0, float width, float height, float texel, bool single = false)
        {
            var points = new[] { side.At(u0, v0), side.At(u0 + width, v0), side.At(u0 + width, v0 + height), side.At(u0, v0 + height) };
            var flip = Vector3.Dot(Vector3.Cross(side.U, side.V), side.Normal) < 0;
            var mesh = new Mesh(points.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(), flip ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 });
            var atlas = new ColorAtlas(mesh, texel, 2048, true);
            var painted = painter.Paint(atlas, false, single);
            if (painted.Length == 0)
                return (painted, 0, 0);

            // Read it back along the axes of the side, whichever way the atlas lies.
            int w = Math.Max(1, (int)(width / atlas.Texel + 0.5f)), h = Math.Max(1, (int)(height / atlas.Texel + 0.5f));
            var uv = atlas.Mesh.Uvs!;
            Vector2 At(int corner)
            {
                var p = points[corner];
                for (var i = 0; i < uv.Length / 2; i++)
                    if ((new Vector3(atlas.Mesh.Positions[3 * i], atlas.Mesh.Positions[3 * i + 1], atlas.Mesh.Positions[3 * i + 2]) - p).LengthSquared() < 1e-6f)
                        return new Vector2(uv[2 * i] * atlas.Width, uv[2 * i + 1] * atlas.Height);
                return Vector2.Zero;
            }
            var upright = !side.IsFloor && !side.IsCeiling;
            var start = At(upright ? 3 : 0);
            Vector2 right = (At(upright ? 2 : 1) - start) / w, down = (At(upright ? 0 : 3) - start) / h;
            var result = new Vector4[w * h];
            for (var i = 0; i < result.Length; i++)
            {
                var at = start + (i % w + 0.5f) * right + (i / w + 0.5f) * down;
                int x = Math.Max(0, Math.Min(atlas.Width - 1, (int)at.X)), y = Math.Max(0, Math.Min(atlas.Height - 1, (int)at.Y));
                result[i] = painted[y * atlas.Width + x];
            }
            return (result, w, h);
        }

        /// Mean colour of a cell in Lab and how uneven it is, or nothing if too little of it is seen.
        static (Vector3, float)? Judge(Vector4[] map, bool[] valid, int w, int x, int y)
        {
            Vector3 sum = Vector3.Zero, squares = Vector3.Zero;
            var n = 0;
            for (var k = 0; k < Cell * Cell; k++)
            {
                var i = (y + k / Cell) * w + x + k % Cell;
                if (!valid[i])
                    continue;
                var lab = ColorSpace.Lab(new Vector3(map[i].X, map[i].Y, map[i].Z));
                (sum, squares, n) = (sum + lab, squares + lab * lab, n + 1);
            }
            if (n < Cell * Cell * 0.8f)
                return null;
            var mean = sum / n;
            return (mean, MathF.Sqrt(Math.Max(0, (squares / n - mean * mean).X)));
        }

        static IEnumerable<int> Around(int i, int w, int h)
        {
            for (var y = Math.Max(0, i / w - 1); y <= Math.Min(h - 1, i / w + 1); y++)
                for (var x = Math.Max(0, i % w - 1); x <= Math.Min(w - 1, i % w + 1); x++)
                    if (y * w + x != i)
                        yield return y * w + x;
        }

        /// The colour with the most others close to it.
        static Vector3 Main(Vector3[] colors)
        {
            var (best, most) = (colors[0], 0);
            foreach (var c in colors)
                if (colors.Count(o => (o - c).Length() < Alike * 0.7f) is var n && n > most)
                    (best, most) = (c, n);
            for (var round = 0; round < 3; round++)
                best = Median(colors.Where(c => (c - best).Length() < Alike).DefaultIfEmpty(best).ToList());
            return best;
        }

        static Vector3 Median(IReadOnlyList<Vector3> all)
        {
            float Middle(Func<Vector3, float> of) => all.Select(of).OrderBy(v => v).ElementAt(all.Count / 2);
            return new Vector3(Middle(c => c.X), Middle(c => c.Y), Middle(c => c.Z));
        }

        void AddPattern(Found found, ColorSurface side, Vector4[] map, bool[] good, int w, int h)
        {
            var level = new float[w * h];
            for (var i = 0; i < level.Length; i++)
                level[i] = good[i] ? ColorSpace.Lab(new Vector3(map[i].X, map[i].Y, map[i].Z)).X : 0;
            level = Detail(level, good, w, h);
            float px = Period(level, good, w, h, 1, 0), py = Period(level, good, w, h, 0, 1);

            // The largest rectangle that shows nothing else. It is a little larger than the pattern, to hide the border.
            var count = new int[(w + 1) * (h + 1)];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    count[(y + 1) * (w + 1) + x + 1] = count[y * (w + 1) + x + 1] + count[(y + 1) * (w + 1) + x] - count[y * (w + 1) + x] + (good[y * w + x] ? 1 : 0);
            var over = (int)(Overlap / Rough);
            // Rather a small one without a flaw than a large one with a gap.
            // One photo has no borders within.
            foreach (var (size, whole, single) in new[] { (0.998f, true), (0.97f, true), (0.97f, false) }.SelectMany(c => new[] { 160, 140, 120, 100, 80, 65, 50, 40, 30 }.Select(s => (s, c.Item1, c.Item2))))
            {
                float sx = Fit(size, px), sy = Fit(size, py);
                int rx = (int)MathF.Ceiling(sx) + over, ry = (int)MathF.Ceiling(sy) + over;
                var (best, at) = (0, 0);
                for (var y = 0; y + ry <= h; y += 2)
                    for (var x = 0; x + rx <= w; x += 2)
                        if (count[(y + ry) * (w + 1) + x + rx] - count[y * (w + 1) + x + rx] - count[(y + ry) * (w + 1) + x] + count[y * (w + 1) + x] is var n && n > best)
                            (best, at) = (n, y * w + x);
                if (best < whole * rx * ry)
                    continue;
                float scaleU = side.Width / w, scaleV = side.Height / h;
                float u = at % w * scaleU, v = at / w * scaleV, width = rx * scaleU, height = ry * scaleV;
                var upright = !side.IsFloor && !side.IsCeiling;
                var (fine, fw, fh) = Look(side, u, upright ? side.Height - v - height : v, width, height, Texel, single);
                if (fw == 0)
                    continue;
                int tw = (int)(sx / rx * fw + 0.5f), th = (int)(sy / ry * fh + 0.5f);
                var pixels = new Vector3[fw * fh];
                for (var i = 0; i < pixels.Length; i++)
                    pixels[i] = new Vector3(fine[i].X, fine[i].Y, fine[i].Z);
                pixels = Turn(Close(Turn(Close(pixels, fw, fh, tw), tw, fh), fh, tw, th), th, tw);
                Even(pixels, tw, th, found.Color);
                var rgb = new byte[3 * pixels.Length];
                for (var i = 0; i < pixels.Length; i++)
                    (rgb[3 * i], rgb[3 * i + 1], rgb[3 * i + 2]) = (ColorSpace.Encode(pixels[i].X), ColorSpace.Encode(pixels[i].Y), ColorSpace.Encode(pixels[i].Z));
                found.Pattern = new Picture(tw, th, rgb);
                found.Size = new Vec2(Math.Round(sx * scaleU, 4), Math.Round(sy * scaleV, 4));
                (found.PeriodX, found.PeriodY) = ((int)px, (int)py);
                return;
            }

            static float Fit(int size, float period) => period <= 0 ? size : Math.Max(1, MathF.Floor(size / period)) * period;
        }

        /// Only what is finer than 7 pixels: joints, not the slow changes between them.
        static float[] Detail(float[] level, bool[] good, int w, int h)
        {
            const int reach = 3;
            var result = new float[level.Length];
            for (var i = 0; i < level.Length; i++)
            {
                if (!good[i])
                    continue;
                var (sum, n) = (0f, 0);
                for (var y = Math.Max(0, i / w - reach); y <= Math.Min(h - 1, i / w + reach); y++)
                    for (var x = Math.Max(0, i % w - reach); x <= Math.Min(w - 1, i % w + reach); x++)
                        if (good[y * w + x])
                            (sum, n) = (sum + level[y * w + x], n + 1);
                result[i] = level[i] - sum / n;
            }
            return result;
        }

        /// The shortest shift, in pixels, after which the surface looks the same, or 0.
        static float Period(float[] level, bool[] good, int w, int h, int dx, int dy)
        {
            const int first = 6, last = 130;
            var alike = new float[last + 2];
            for (var shift = 1; shift <= last + 1; shift++)
            {
                double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
                var n = 0;
                for (var y = 0; y + shift * dy < h; y += 1 + dx)
                    for (var x = 0; x + shift * dx < w; x += 1 + dy)
                    {
                        int i = y * w + x, j = i + shift * (dy * w + dx);
                        if (!good[i] || !good[j])
                            continue;
                        double p = level[i], q = level[j];
                        (a, b, aa, bb, ab, n) = (a + p, b + q, aa + p * p, bb + q * q, ab + p * q, n + 1);
                    }
                var spread = (aa - a * a / Math.Max(1, n)) * (bb - b * b / Math.Max(1, n));
                alike[shift] = n < 400 || spread <= 0 ? 0 : (float)((ab - a * b / n) / Math.Sqrt(spread));
            }
            var top = 0f;
            for (var s = first; s <= last; s++)
                if (Peak(s))
                    top = Math.Max(top, alike[s]);
            if (top < 0.3f)
                return 0;
            for (var s = first; s <= last; s++)
                if (Peak(s) && alike[s] > 0.75f * top)
                {
                    // Several repetitions together tell the period better than one pixel.
                    var period = Between(s);
                    for (var times = 2; times * period < last; times++)
                    {
                        var near = (int)(times * period + 0.5f);
                        var best = Enumerable.Range(Math.Max(1, near - 1), 3).Where(t => t <= last).OrderByDescending(t => alike[t]).First();
                        if (!Peak(best) || alike[best] < 0.5f * top)
                            break;
                        period = Between(best) / times;
                    }
                    return period;
                }
            return 0;

            bool Peak(int s) => Enumerable.Range(Math.Max(1, s - 3), 7).All(t => t > last + 1 || alike[t] <= alike[s]);
            float Between(int s) => s + 0.5f * (alike[s - 1] - alike[s + 1]) / Math.Min(-1e-6f, alike[s - 1] - 2 * alike[s] + alike[s + 1]);
        }

        /// Makes the left and right side meet: what lies beyond the right side is laid over the left one, cut where both differ least.
        static Vector3[] Close(Vector3[] from, int width, int height, int size)
        {
            var over = width - size;
            var result = new Vector3[size * height];
            var cost = new float[over * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < over; x++)
                {
                    var best = y == 0 ? 0 : float.MaxValue;
                    for (var k = Math.Max(0, x - 1); y > 0 && k <= Math.Min(over - 1, x + 1); k++)
                        best = Math.Min(best, cost[(y - 1) * over + k]);
                    var edge = Math.Min(x, over - 1 - x) < 5 ? 1f : 0;
                    cost[y * over + x] = best + (from[y * width + x] - from[y * width + size + x]).LengthSquared() + edge;
                }
            var cut = 0;
            for (var y = height - 1; y >= 0; y--)
            {
                var (low, high) = y == height - 1 ? (0, over - 1) : (Math.Max(0, cut - 1), Math.Min(over - 1, cut + 1));
                cut = low;
                for (var x = low; x <= high; x++)
                    if (cost[y * over + x] < cost[y * over + cut])
                        cut = x;
                for (var x = 0; x < size; x++)
                {
                    var own = from[y * width + x];
                    result[y * size + x] = x >= over ? own : Vector3.Lerp(from[y * width + size + x], own, Math.Max(0, Math.Min(1, (x - cut) / 6f + 0.5f)));
                }
            }
            return result;
        }

        static Vector3[] Turn(Vector3[] from, int width, int height)
        {
            var result = new Vector3[from.Length];
            for (var i = 0; i < from.Length; i++)
                result[i % width * height + i / width] = from[i];
            return result;
        }

        /// Takes out slow changes, which would show as a grid of light and dark once the pattern is repeated.
        static void Even(Vector3[] pixels, int w, int h, Vector3 color)
        {
            const int parts = 4;
            var sums = new Vector4[parts * parts];
            for (var i = 0; i < pixels.Length; i++)
                sums[i / w * parts / h * parts + i % w * parts / w] += new Vector4(pixels[i], 1);
            var mean = sums.Aggregate(Vector4.Zero, (a, b) => a + b);
            var level = new Vector3(mean.X, mean.Y, mean.Z) / mean.W;
            for (var i = 0; i < pixels.Length; i++)
            {
                float x = (i % w + 0.5f) * parts / w - 0.5f + parts, y = (i / w + 0.5f) * parts / h - 0.5f + parts;
                int a = (int)x, b = (int)y;
                Vector4 At(int k, int l) => sums[l % parts * parts + k % parts];
                var around = Vector4.Lerp(Vector4.Lerp(At(a, b), At(a + 1, b), x - a), Vector4.Lerp(At(a, b + 1), At(a + 1, b + 1), x - a), y - b);
                pixels[i] *= level * around.W / Vector3.Max(new Vector3(1e-4f), new Vector3(around.X, around.Y, around.Z));
            }
        }

        public static string NameOf(byte[] png)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(png)).Replace("-", "").ToLowerInvariant() + ".png";
        }
    }
}
