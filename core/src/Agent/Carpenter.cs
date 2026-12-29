using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Vistara.Core.Agent
{
    public enum Shape { Box, Cylinder, Ball, Cushion }

    /// One simple body of a piece. X is right, Y up from the floor and Z to the front. Position is the middle of its lower side.
    public sealed record Piece(Shape Shape, Vec3 Position, Vec3 Size, string Color);

    /// Builds furniture of simple bodies, for pieces that nobody has a model of.
    public static class Carpenter
    {
        public const int Most = 300;
        const int Around = 24;

        public static (byte[] Glb, Vec3 Size) Build(IReadOnlyList<Piece> pieces)
        {
            if (pieces.Count == 0 || pieces.Count > Most)
                throw new FormatException($"A piece needs 1 to {Most} parts.");
            var colors = pieces.Select(p => p.Color).Distinct().ToArray();
            var positions = new List<float>();
            var uvs = new List<float>();
            var triangles = new List<int>();
            foreach (var piece in pieces)
            {
                if (!(Math.Min(piece.Size.X, Math.Min(piece.Size.Y, piece.Size.Z)) > 0.0005) || Math.Max(piece.Size.X, Math.Max(piece.Size.Y, piece.Size.Z)) > 30)
                    throw new FormatException("A part is too small or too large. Sizes are metres.");
                var color = (Array.IndexOf(colors, piece.Color) + 0.5f) / colors.Length;
                // The middle and the direction of each corner, so that all faces look outwards.
                foreach (var face in Faces(piece.Shape))
                {
                    var first = positions.Count / 3;
                    foreach (var (x, y, z) in face)
                    {
                        positions.AddRange(new[] { (float)(piece.Position.X + x * piece.Size.X), (float)(piece.Position.Y + (y + 0.5) * piece.Size.Y), (float)(piece.Position.Z + z * piece.Size.Z) });
                        uvs.AddRange(new[] { color, 0.5f });
                    }
                    for (var i = 1; i + 1 < face.Length; i++)
                        triangles.AddRange(new[] { first, first + i, first + i + 1 });
                }
            }
            const int Pixels = 4;
            var rgb = new byte[colors.Length * Pixels * Pixels * 3];
            for (var i = 0; i < rgb.Length / 3; i++)
                for (var c = 0; c < 3; c++)
                    rgb[i * 3 + c] = Convert.ToByte(colors[i % (colors.Length * Pixels) / Pixels].Substring(1 + c * 2, 2), 16);
            using var file = new MemoryStream();
            Glb.Write(file, new Mesh(positions.ToArray(), triangles.ToArray(), uvs.ToArray()), ColorFiles.WritePng(new Picture(colors.Length * Pixels, Pixels, rgb)));
            double Span(int axis) => positions.Where((_, i) => i % 3 == axis).Max() - positions.Where((_, i) => i % 3 == axis).Min();
            return (file.ToArray(), new Vec3(Math.Round(Span(0), 4), Math.Round(Span(1), 4), Math.Round(Span(2), 4)));
        }

        /// Counter-clockwise from outside, in a cube from -0.5 to 0.5.
        static IEnumerable<(double X, double Y, double Z)[]> Faces(Shape shape)
        {
            const double h = 0.5;
            if (shape == Shape.Box)
            {
                yield return new[] { (-h, -h, h), (h, -h, h), (h, h, h), (-h, h, h) };
                yield return new[] { (h, -h, -h), (-h, -h, -h), (-h, h, -h), (h, h, -h) };
                yield return new[] { (h, -h, h), (h, -h, -h), (h, h, -h), (h, h, h) };
                yield return new[] { (-h, -h, -h), (-h, -h, h), (-h, h, h), (-h, h, -h) };
                yield return new[] { (-h, h, h), (h, h, h), (h, h, -h), (-h, h, -h) };
                yield return new[] { (-h, -h, -h), (h, -h, -h), (h, -h, h), (-h, -h, h) };
                yield break;
            }
            // A cushion is a ball that is nearly a box.
            static double Bent(double wave, double by) => Math.Sign(wave) * Math.Pow(Math.Abs(wave), by);
            var by = shape == Shape.Cushion ? 0.35 : 1;
            (double, double) Circle(int i, double by) => (Bent(Math.Sin(2 * Math.PI * (i % Around) / Around), by), Bent(Math.Cos(2 * Math.PI * (i % Around) / Around), by));
            if (shape == Shape.Cylinder)
            {
                (double, double, double) Rim(int i, double y)
                {
                    var (x, z) = Circle(i, 1);
                    return (x * h, y, z * h);
                }
                for (var i = 0; i < Around; i++)
                    yield return new[] { Rim(i, -h), Rim(i + 1, -h), Rim(i + 1, h), Rim(i, h) };
                yield return Enumerable.Range(0, Around).Select(i => Rim(i, h)).ToArray();
                yield return Enumerable.Range(0, Around).Select(i => Rim(Around - i, -h)).ToArray();
                yield break;
            }
            const int Rings = 12;
            (double, double, double) On(int i, int ring)
            {
                var angle = Math.PI * ring / Rings - Math.PI / 2;
                var (wide, up) = (ring == 0 || ring == Rings ? 0 : Bent(Math.Cos(angle), by), Bent(Math.Sin(angle), by));
                var (x, z) = Circle(i, by);
                return (x * wide * h, up * h, z * wide * h);
            }
            for (var ring = 0; ring < Rings; ring++)
                for (var i = 0; i < Around; i++)
                    yield return ring == 0 ? new[] { On(i, 0), On(i + 1, 1), On(i, 1) }
                        : ring == Rings - 1 ? new[] { On(i, ring), On(i + 1, ring), On(i, Rings) }
                        : new[] { On(i, ring), On(i + 1, ring), On(i + 1, ring + 1), On(i, ring + 1) };
        }
    }
}
