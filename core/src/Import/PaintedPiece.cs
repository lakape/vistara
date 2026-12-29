using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// Makes a model of a surface whose colour is known at every point.
    public static class PaintedPiece
    {
        /// The colours from 0 to 1 as they are in a picture, for points of the surface and the directions it faces there.
        public delegate Vector3[] Colors(Vector3[] points, Vector3[] normals);

        /// The surface with fewer triangles and a texture, then moved by a matrix. Lengths count in metres.
        public static byte[] Write(Mesh mesh, int mostTriangles, int mostPixels, Colors colors, Matrix4x4 place)
        {
            var points = Surface.Points(mesh);
            if (mesh.Triangles.Length / 3 > mostTriangles)
            {
                var simple = new Simplifier(points, new Vector2[points.Length], mesh.Triangles, new int[mesh.Triangles.Length / 3]);
                simple.Run(mostTriangles);
                var numbers = new Dictionary<int, int>();
                var kept = new List<Vector3>();
                var corners = simple.Corners.Select(c =>
                {
                    if (!numbers.TryGetValue(simple.PointOf(c), out var at))
                    {
                        numbers[simple.PointOf(c)] = at = kept.Count;
                        kept.Add(simple.PlaceOf(c));
                    }
                    return at;
                }).ToArray();
                (points, mesh) = (kept.ToArray(), new Mesh(Flat(kept), corners));
            }
            var atlas = new ColorAtlas(mesh, 0.001f, mostPixels);
            var (where, faces, pixels) = (new List<Vector3>(), new List<Vector3>(), new List<int>());
            for (var i = 0; i < atlas.Owner.Length; i++)
            {
                if (atlas.Owner[i] < 0)
                    continue;
                var f = atlas.Faces[atlas.Owner[i]];
                var (b, c) = Shares(f, new Vector2(i % atlas.Width + 0.5f, i / atlas.Width + 0.5f));
                where.Add(atlas.Position[f.A] * (1 - b - c) + atlas.Position[f.B] * b + atlas.Position[f.C] * c);
                faces.Add(Surface.Unit(atlas.Normal[f.A] * (1 - b - c) + atlas.Normal[f.B] * b + atlas.Normal[f.C] * c));
                pixels.Add(i);
            }
            var found = colors(where.ToArray(), faces.ToArray());
            var painted = new Vector4[atlas.Owner.Length];
            for (var i = 0; i < found.Length; i++)
                painted[pixels[i]] = new Vector4(found[i], 1);
            ColorPainter.Bleed(atlas, painted);
            var rgb = new byte[painted.Length * 3];
            Parallel.For(0, painted.Length, i =>
            {
                for (var k = 0; k < 3; k++)
                    rgb[i * 3 + k] = (byte)(Math.Clamp(k == 0 ? painted[i].X : k == 1 ? painted[i].Y : painted[i].Z, 0, 1) * 255 + 0.5f);
            });
            var moved = Surface.Points(atlas.Mesh).Select(p => Vector3.Transform(p, place)).ToList();
            using var file = new MemoryStream();
            Glb.Write(file, new Mesh(Flat(moved), atlas.Mesh.Triangles, atlas.Mesh.Uvs), ColorFiles.WritePng(new Picture(atlas.Width, atlas.Height, rgb)));
            return file.ToArray();
        }

        static float[] Flat(List<Vector3> points) => points.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();

        static (float B, float C) Shares(ColorAtlas.Face f, Vector2 p)
        {
            var (b, c, d) = (f.Ub - f.Ua, f.Uc - f.Ua, p - f.Ua);
            var det = b.X * c.Y - c.X * b.Y;
            return Math.Abs(det) < 1e-9f ? (0, 0) : ((d.X * c.Y - c.X * d.Y) / det, (b.X * d.Y - d.X * b.Y) / det);
        }
    }
}
