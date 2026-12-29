using System;
using System.Collections.Generic;

namespace Vistara.Core
{
    /// What a surface can be covered with, besides paint and pictures.
    public enum Pattern { Planks, Herringbone, Tiles, Metro, Stripes, Woodchip, Concrete }

    /// Draws the patterns. They are nearly white, so that the colour of the material shows, and the same on every device.
    public static class Patterns
    {
        /// Pieces next to each other in one repetition, their usual width in metres, and how high a repetition is compared to its width.
        static readonly Dictionary<Pattern, (int Pieces, double Width, double Shape, double Roughness, string Color)> Usual =
            new Dictionary<Pattern, (int, double, double, double, string)>
            {
                [Pattern.Planks] = (8, 0.15, 2, 0.5, "#b98f63"),
                [Pattern.Herringbone] = (16, 0.07, 1, 0.5, "#a97c50"),
                [Pattern.Tiles] = (4, 0.3, 1, 0.3, "#d8d5cf"),
                [Pattern.Metro] = (4, 0.15, 1, 0.25, "#f4f2ee"),
                [Pattern.Stripes] = (8, 0.05, 1, 0.8, "#d9c7ae"),
                [Pattern.Woodchip] = (1, 0.6, 1, 0.9, "#f4f2ee"),
                [Pattern.Concrete] = (1, 2, 1, 0.8, "#b4b2ae"),
            };

        /// Woodchip and concrete have no single pieces.
        public static bool HasPieces(Pattern pattern) => Usual[pattern].Pieces > 1;

        public static bool IsWood(Pattern pattern) => pattern == Pattern.Planks || pattern == Pattern.Herringbone;

        public static Material Cover(Pattern pattern)
        {
            var usual = Usual[pattern];
            return WithPiece(new Material { Pattern = pattern, Color = usual.Color, Roughness = usual.Roughness }, usual.Width);
        }

        /// The width of one plank, tile or stripe. For a picture it is the width of the whole picture.
        public static double PieceOf(Material material)
        {
            var width = material.TextureSize?.X ?? 1;
            return material.Pattern is { } pattern ? width / Usual[pattern].Pieces : width;
        }

        public static Material WithPiece(Material material, double width)
        {
            var (all, shape) = material.Pattern is { } pattern ? (width * Usual[pattern].Pieces, Usual[pattern].Shape)
                : (width, material.TextureSize is { } size ? size.Y / size.X : 1);
            return material with { TextureSize = new Vec2(all, all * shape) };
        }

        /// One repetition, 8 bit per channel, red first, rows from the bottom as Unity wants them. A turned pattern runs across.
        public static (int Width, int Height, byte[] Rgb) Draw(Pattern pattern, bool turned, int width)
        {
            var height = (int)(width * Usual[pattern].Shape);
            var rgb = new byte[width * height * 3];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    // The middle of the pixel, from 0 to 1 over the repetition.
                    double u = (x + 0.5) / width, v = (y + 0.5) / height;
                    var (light, warm) = pattern switch
                    {
                        Pattern.Planks => Planks(u, v, 1.0 / width),
                        Pattern.Herringbone => Herringbone(u, v, 1.0 / width),
                        Pattern.Tiles => Tiles(u * 4, v * 4, 4.0 / width),
                        Pattern.Metro => Metro(u, v, 1.0 / width),
                        Pattern.Stripes => ((int)(u * 8) % 2 == 0 ? 1 : 0.86, 0),
                        Pattern.Woodchip => (Woodchip(u, v), 0),
                        _ => (0.84 + 0.14 * Cloud(u, v, 3, 5, 71) - 0.05 * Math.Pow(Noise(u, v, 90, 90, 72), 4), 0),
                    };
                    var at = turned ? (x * height + y) * 3 : (y * width + x) * 3;
                    for (var c = 0; c < 3; c++)
                        rgb[at + c] = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, light - warm * (c - 1) * 0.5)));
                }
            return turned ? (height, width, rgb) : (width, height, rgb);
        }

        static (double, double) Planks(double u, double v, double pixel)
        {
            var row = (int)(u * 8);
            var across = u * 8 - row;
            // 2 joints per plank and repetition, never beside those of the next plank.
            var along = (v * 2 + Hash(row, 0, 11) * 0.3 + row * 5 % 8 / 8.0) % 2;
            var board = (int)along;
            var gap = Math.Min(Edge(across, 0.012, 8 * pixel), Edge(along - board, 0.0012, 2 * pixel / 2));
            var (light, warm) = Wood(across + row * 3, v, 24, 6, row * 2 + board);
            return (light * (0.45 + 0.55 * gap), warm);
        }

        static (double, double) Herringbone(double u, double v, double pixel)
        {
            const int Cells = 16, Long = 4;
            double x = u * Cells, y = v * Cells;
            var (i, j) = ((int)x, (int)y);
            var k = ((i - j) % (2 * Long) + 2 * Long) % (2 * Long);
            var lies = k < Long;
            var (along, across) = lies ? (k + x - i, y - j) : (2 * Long - 1 - k + y - j, x - i);
            // The cell where the block starts names it, also across the edge of the repetition.
            var (a, b) = lies ? ((i - k + Cells) % Cells, j) : (i, (j - (2 * Long - 1 - k) + Cells) % Cells);
            var gap = Math.Min(Edge(across, 0.02, Cells * pixel), Edge(along / Long, 0.005, Cells * pixel / Long));
            var (light, warm) = Wood(across + a, along / Long, 1000, 2, a * 31 + b * 7 + (lies ? 0 : 500));
            return (light * (0.45 + 0.55 * gap), warm);
        }

        /// Fine lines along the board and a tone of its own. The period is that of the whole repetition along it.
        static (double, double) Wood(double across, double along, int wide, int period, int board)
        {
            var bend = 0.35 * Noise(across * 1.5 / wide, along, Math.Max(1, wide * 3 / 2), period, board + 100);
            var grain = Noise((across + bend) * 9 / wide, along, wide * 9, period * 2, board + 200) * 0.6 + Noise(across * 30 / wide, along, wide * 30, period * 6, board + 300) * 0.4;
            var tone = Hash(board, 3, 17);
            return (0.8 + 0.12 * tone + 0.12 * (grain - 0.5), 0.05 * (Hash(board, 5, 19) - 0.3));
        }

        static (double, double) Tiles(double x, double y, double pixel)
        {
            var (i, j) = ((int)x, (int)y);
            var gap = Math.Min(Edge(x - i, 0.008, pixel), Edge(y - j, 0.008, pixel));
            var light = 0.93 + 0.05 * Hash(i, j, 23) + 0.03 * (Cloud(x / 4, y / 4, 4, 3, 24) - 0.5);
            return (0.66 + (light - 0.66) * gap, 0);
        }

        static (double, double) Metro(double u, double v, double pixel)
        {
            var row = (int)(v * 8);
            var x = (u * 4 + row % 2 * 0.5) % 4;
            var (i, across, up) = ((int)x, x - (int)x, v * 8 - row);
            var gap = Math.Min(Edge(across, 0.012, 4 * pixel), Edge(up, 0.024, 8 * pixel));
            // The edges are cut at an angle.
            var facet = Edge(across, 0.07, 4 * pixel) * Edge(up, 0.14, 8 * pixel);
            var light = 0.95 + 0.03 * Hash(i, row, 29) - (1 - facet) * (up > 0.5 ? 0.02 : 0.09);
            return (0.68 + (light - 0.68) * gap, 0);
        }

        static double Woodchip(double u, double v)
        {
            var chips = Math.Max(0, Noise(u, v, 110, 60, 41) - 0.62) + Math.Max(0, Noise(u, v, 55, 120, 42) - 0.66);
            var behind = Math.Max(0, Noise(u + 0.004, v + 0.004, 110, 60, 41) - 0.62) + Math.Max(0, Noise(u + 0.004, v + 0.004, 55, 120, 42) - 0.66);
            return 0.95 + 0.5 * (chips - behind);
        }

        // Pieces

        /// 0 in the joint around a piece from 0 to 1, 1 on the piece, soft over one pixel.
        static double Edge(double at, double joint, double pixel)
        {
            var inside = Math.Min(at, 1 - at) - joint;
            return Math.Max(0, Math.Min(1, inside / Math.Max(pixel, 1e-9) + 0.5));
        }

        static double Cloud(double u, double v, int first, int octaves, int seed)
        {
            double sum = 0, most = 0, size = 1;
            for (var i = 0; i < octaves; i++, first *= 2, size /= 2)
            {
                sum += size * Noise(u, v, first, first, seed + i);
                most += size;
            }
            return sum / most;
        }

        /// From 0 to 1, without a seam between 2 repetitions.
        static double Noise(double u, double v, int across, int up, int seed)
        {
            double x = u * across, y = v * up;
            var (i, j) = ((int)Math.Floor(x), (int)Math.Floor(y));
            double a = x - i, b = y - j;
            (a, b) = (a * a * (3 - 2 * a), b * b * (3 - 2 * b));
            double At(int p, int q) => Hash((p % across + across) % across, (q % up + up) % up, seed);
            return (At(i, j) * (1 - a) + At(i + 1, j) * a) * (1 - b) + (At(i, j + 1) * (1 - a) + At(i + 1, j + 1) * a) * b;
        }

        /// Looks random, but is the same everywhere and always.
        static double Hash(int x, int y, int seed)
        {
            unchecked
            {
                var h = (uint)(x * 374761393 + y * 668265263 + seed * 1274126177);
                h = (h ^ (h >> 13)) * 1274126177;
                h = (h ^ (h >> 16)) * 2246822519;
                return ((h ^ (h >> 13)) & 0xFFFFFF) / (double)0x1000000;
            }
        }
    }
}
