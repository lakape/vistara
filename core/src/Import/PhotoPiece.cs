using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// A stand-in for a piece of furniture of which there is only a photo and its size: the outline in the photo, as deep as the piece.
    public sealed class PhotoPiece
    {
        /// Of the texture and of the outline, along the longer side.
        const int MostPixels = 1024, MostCells = 160;
        /// How far a colour may be from that of the background. Beyond the lower one it may only fade, as a shadow does:
        /// the edge of something white on white is a small step.
        const int Tolerance = 24, Sure = 8, Fade = 5;

        readonly Picture picture;
        readonly bool[] covered;
        readonly bool[] inside;
        readonly int columns, rows;

        /// 8 bit per channel, red first, rows from the top. Some pictures say themselves what belongs to the piece: 255 does, 0 does not.
        public PhotoPiece(int width, int height, byte[] rgb, byte[]? cover = null)
        {
            if (width < 1 || height < 1 || rgb.Length != width * height * 3)
                throw new ArgumentException("Not a picture.");
            var small = Shrink(width, height, rgb);
            if (cover != null && cover.All(c => c == 255))
                cover = null;
            // The same way as the colours, which have 3 values per pixel.
            var piece = cover == null ? Piece(small) : Shrink(width, height, cover.SelectMany(c => new[] { c, c, c }).ToArray()).Rgb.Where((_, i) => i % 3 == 0).Select(c => c > 127).ToArray();
            // The piece beside it that the photo cuts off.
            if (cover != null)
                Tidy(piece, small.Width, small.Height, 8);
            if (!piece.Contains(true))
                throw new FormatException("There is nothing to see in this picture.");
            HasGround = piece.Contains(false);
            (picture, piece) = Crop(small, piece);
            inside = piece;
            Bleed(picture, piece);
            var cell = Math.Max(1, Math.Max(picture.Width, picture.Height) / (double)MostCells);
            (columns, rows) = ((int)Math.Ceiling(picture.Width / cell), (int)Math.Ceiling(picture.Height / cell));
            covered = Cells(piece);
        }

        /// Whether the piece stands out from an even background.
        public bool HasGround { get; }

        /// The piece in the middle of a square with this many pixels per side, of which its longer side fills a share.
        /// Red, green and blue from 0 to 1 for each pixel, and how much of the pixel belongs to the piece.
        public (float[] Rgb, float[] Share) Framed(int side, double fills)
        {
            var (rgb, share) = (new float[side * side * 3], new float[side * side]);
            var step = Math.Max(picture.Width, picture.Height) / (side * fills);
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    // The mean of 4 x 4 places in the pixel.
                    for (var k = 0; k < 16; k++)
                    {
                        var u = (int)Math.Floor((x + (k % 4 + 0.5) / 4 - side / 2.0) * step + picture.Width / 2.0);
                        var v = (int)Math.Floor((y + (k / 4 + 0.5) / 4 - side / 2.0) * step + picture.Height / 2.0);
                        var i = Math.Clamp(v, 0, picture.Height - 1) * picture.Width + Math.Clamp(u, 0, picture.Width - 1);
                        if (u >= 0 && v >= 0 && u < picture.Width && v < picture.Height && inside[i])
                            share[y * side + x] += 1 / 16f;
                        for (var c = 0; c < 3; c++)
                            rgb[(y * side + x) * 3 + c] += picture.Rgb[i * 3 + c] / (16 * 255f);
                    }
                }
            return (rgb, share);
        }

        /// Width by height of what is left without the empty border.
        public double Shape => (double)picture.Width / picture.Height;

        public byte[] Png() => ColorFiles.WritePng(picture);

        /// Stands upright with its front to positive z.
        public Mesh Mesh(Vec3 size)
        {
            var positions = new List<float>();
            var uvs = new List<float>();
            var triangles = new List<int>();
            bool Is(int x, int y) => x >= 0 && y >= 0 && x < columns && y < rows && covered[y * columns + x];
            float X(double x) => (float)((x / columns - 0.5) * size.X);
            float Y(double y) => (float)((0.5 - y / rows) * size.Y);
            var half = (float)(size.Z / 2);

            // The corners counter-clockwise from outside, each with its place in the picture in cells.
            void Quad(params (float X, float Y, float Z, double U, double V)[] corners)
            {
                var n = positions.Count / 3;
                foreach (var c in corners)
                {
                    positions.AddRange(new[] { c.X, c.Y, c.Z });
                    uvs.AddRange(new[] { (float)(c.U / columns), (float)(c.V / rows) });
                }
                triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
            }

            foreach (var (left, upper, right, lower) in Rectangles())
            {
                // They overlap a little. Otherwise light shines through the seams, as their corners do not meet.
                var (top, bottom) = (Math.Max(0, upper - 0.05), Math.Min(rows, lower + 0.05));
                Quad((X(left), Y(bottom), half, left, bottom), (X(right), Y(bottom), half, right, bottom), (X(right), Y(top), half, right, top), (X(left), Y(top), half, left, top));
                Quad((X(right), Y(bottom), -half, right, bottom), (X(left), Y(bottom), -half, left, bottom), (X(left), Y(top), -half, left, top), (X(right), Y(top), -half, right, top));
            }
            // The sides have the colour of the edge next to them.
            for (var x = 0; x < columns; x++)
                foreach (var side in new[] { -1, 1 })
                    foreach (var (from, to) in Runs(rows, y => Is(x, y) && !Is(x + side, y)))
                    {
                        var (at, u) = (X(side < 0 ? x : x + 1), x + 0.5);
                        Quad((at, Y(to), half * side, u, to), (at, Y(to), -half * side, u, to), (at, Y(from), -half * side, u, from), (at, Y(from), half * side, u, from));
                    }
            for (var y = 0; y < rows; y++)
                foreach (var side in new[] { -1, 1 })
                    foreach (var (from, to) in Runs(columns, x => Is(x, y) && !Is(x, y + side)))
                    {
                        var (at, v) = (Y(side < 0 ? y : y + 1), y + 0.5);
                        Quad((X(from), at, half * side, from, v), (X(from), at, -half * side, from, v), (X(to), at, -half * side, to, v), (X(to), at, half * side, to, v));
                    }
            return new Mesh(positions.ToArray(), triangles.ToArray(), uvs.ToArray());
        }

        static IEnumerable<(int From, int To)> Runs(int count, Func<int, bool> isIn)
        {
            for (var i = 0; i < count; i++)
            {
                if (!isIn(i))
                    continue;
                var from = i;
                while (i < count && isIn(i))
                    i++;
                yield return (from, i);
            }
        }

        /// The covered cells in few rectangles.
        IEnumerable<(int Left, int Top, int Right, int Bottom)> Rectangles()
        {
            var open = new Dictionary<(int, int), int>();
            for (var y = 0; y <= rows; y++)
            {
                var row = y;
                var now = y == rows ? new HashSet<(int, int)>() : Runs(columns, x => covered[row * columns + x]).ToHashSet();
                foreach (var run in open.Keys.Where(r => !now.Contains(r)).ToArray())
                {
                    yield return (run.Item1, open[run], run.Item2, y);
                    open.Remove(run);
                }
                foreach (var run in now)
                    if (!open.ContainsKey(run))
                        open[run] = y;
            }
        }

        bool[] Cells(bool[] piece)
        {
            var inside = new int[columns * rows];
            var all = new int[columns * rows];
            for (var y = 0; y < picture.Height; y++)
                for (var x = 0; x < picture.Width; x++)
                {
                    var cell = y * rows / picture.Height * columns + x * columns / picture.Width;
                    all[cell]++;
                    if (piece[y * picture.Width + x])
                        inside[cell]++;
                }
            // Thin legs count too.
            return inside.Select((n, i) => n > 0 && n * 3 >= all[i]).ToArray();
        }

        // The photo

        static Picture Shrink(int width, int height, byte[] rgb)
        {
            var by = Math.Min(1, MostPixels / (double)Math.Max(width, height));
            var (w, h) = (Math.Max(1, (int)(width * by)), Math.Max(1, (int)(height * by)));
            var small = new byte[w * h * 3];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    int top = (int)((long)y * height / h), bottom = Math.Max(top + 1, (int)((long)(y + 1) * height / h));
                    int left = (int)((long)x * width / w), right = Math.Max(left + 1, (int)((long)(x + 1) * width / w));
                    for (var c = 0; c < 3; c++)
                    {
                        var sum = 0L;
                        for (var v = top; v < bottom; v++)
                            for (var u = left; u < right; u++)
                                sum += rgb[(v * width + u) * 3 + c];
                        small[(y * w + x) * 3 + c] = (byte)(sum / ((bottom - top) * (right - left)));
                    }
                }
            return new Picture(w, h, small);
        }

        /// Which pixels show the piece: all that the even background at the border does not reach. Without such a background it is the whole photo.
        static bool[] Piece(Picture p)
        {
            var (w, h) = (p.Width, p.Height);
            var border = Enumerable.Range(0, w).SelectMany(x => new[] { x, (h - 1) * w + x }).Concat(Enumerable.Range(0, h).SelectMany(y => new[] { y * w, y * w + w - 1 })).Distinct().ToArray();
            var ground = Enumerable.Range(0, 3).Select(c => (int)border.Select(i => p.Rgb[i * 3 + c]).OrderBy(v => v).ElementAt(border.Length / 2)).ToArray();
            bool IsNear(int i, int most) => Math.Abs(p.Rgb[i * 3] - ground[0]) <= most && Math.Abs(p.Rgb[i * 3 + 1] - ground[1]) <= most && Math.Abs(p.Rgb[i * 3 + 2] - ground[2]) <= most;
            bool IsGround(int i) => IsNear(i, Tolerance);
            bool Goes(int from, int to) => IsNear(to, Sure) || (IsGround(to) && Enumerable.Range(0, 3).All(c => Math.Abs(p.Rgb[from * 3 + c] - p.Rgb[to * 3 + c]) <= Fade));

            var whole = Enumerable.Repeat(true, w * h).ToArray();
            if (border.Count(IsGround) < border.Length * 0.7)
                return whole;
            var piece = (bool[])whole.Clone();
            foreach (var i in border.Where(IsGround))
                Spread(i, piece, w, h, Goes, null);

            // What is small beside the piece is a logo or dirt.
            return Tidy(piece, w, h, 50) < w * h / 100 ? whole : piece;
        }

        /// Clears the parts that are so many times smaller than the largest one, and says how large that is.
        static int Tidy(bool[] piece, int w, int h, int times)
        {
            var left = (bool[])piece.Clone();
            var parts = new List<List<int>>();
            for (var i = 0; i < left.Length; i++)
                if (left[i])
                    Spread(i, left, w, h, (_, __) => true, parts);
            var most = parts.Select(part => part.Count).DefaultIfEmpty(0).Max();
            foreach (var part in parts.Where(part => part.Count * times < most))
                foreach (var i in part)
                    piece[i] = false;
            return most;
        }

        /// Clears everything that is connected with a pixel.
        static void Spread(int from, bool[] set, int w, int h, Func<int, int, bool> goes, List<List<int>>? parts)
        {
            if (!set[from])
                return;
            var found = new List<int> { from };
            set[from] = false;
            for (var n = 0; n < found.Count; n++)
                foreach (var i in Around(found[n], w, h))
                    if (set[i] && goes(found[n], i))
                    {
                        set[i] = false;
                        found.Add(i);
                    }
            parts?.Add(found);
        }

        static IEnumerable<int> Around(int i, int w, int h)
        {
            var (x, y) = (i % w, i / w);
            if (x > 0)
                yield return i - 1;
            if (x < w - 1)
                yield return i + 1;
            if (y > 0)
                yield return i - w;
            if (y < h - 1)
                yield return i + w;
        }

        static (Picture, bool[]) Crop(Picture p, bool[] piece)
        {
            var seen = Enumerable.Range(0, piece.Length).Where(i => piece[i]).ToArray();
            int left = seen.Min(i => i % p.Width), right = seen.Max(i => i % p.Width) + 1, top = seen[0] / p.Width, bottom = seen[seen.Length - 1] / p.Width + 1;
            var (w, h) = (right - left, bottom - top);
            var (rgb, inside) = (new byte[w * h * 3], new bool[w * h]);
            for (var y = 0; y < h; y++)
            {
                Array.Copy(p.Rgb, ((y + top) * p.Width + left) * 3, rgb, y * w * 3, w * 3);
                Array.Copy(piece, (y + top) * p.Width + left, inside, y * w, w);
            }
            return (new Picture(w, h, rgb), inside);
        }

        /// Colours of the piece go on over the background, so that it does not shine through at the edges.
        static void Bleed(Picture p, bool[] piece)
        {
            var (w, h) = (p.Width, p.Height);
            // The outermost pixels are mixed with the background already. Something thinner than that keeps them.
            var known = piece.Select((is_, i) => is_ && Around(i, w, h).All(n => piece[n])).ToArray();
            if (!known.Any(k => k))
                known = (bool[])piece.Clone();
            var next = new List<int>(Enumerable.Range(0, known.Length).Where(i => known[i]));
            for (var n = 0; n < next.Count; n++)
                foreach (var i in Around(next[n], w, h))
                    if (!known[i])
                    {
                        known[i] = true;
                        Array.Copy(p.Rgb, next[n] * 3, p.Rgb, i * 3, 3);
                        next.Add(i);
                    }
        }
    }
}
