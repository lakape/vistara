using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json.Linq;

namespace Vistara.Core
{
    /// Writes a mesh as binary glTF 2.0: one node, one material, at most one texture.
    public static class Glb
    {
        /// Edges sharper than this stay sharp.
        static readonly float Crease = (float)Math.Cos(50 * Math.PI / 180);

        /// The texture is a PNG or JPEG and needs a mesh with uvs. The model is centred on its bounding box, in metres, unless it has to stay in its place.
        public static void Write(Stream stream, Mesh mesh, byte[]? texture = null, bool staysInPlace = false)
        {
            if (mesh.Triangles.Length == 0)
                throw new ArgumentException("The mesh is empty.");
            if (texture != null && !IsPicture(texture))
                throw new ArgumentException("The texture is neither PNG nor JPEG.");
            if (texture != null && mesh.Uvs == null)
                throw new ArgumentException("A texture needs uvs.");
            var (positions, normals, uvs, corners) = Vertices(mesh);
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var p in positions)
                (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
            var centre = staysInPlace ? Vector3.Zero : (low + high) / 2;

            var file = new GlbWriter();
            var attributes = new JObject
            {
                ["POSITION"] = file.Add(positions.Select(p => p - centre).ToArray(), true),
                ["NORMAL"] = file.Add(normals.ToArray(), false),
            };
            if (texture != null)
                attributes["TEXCOORD_0"] = file.Add(uvs.ToArray());
            var part = new JObject { ["attributes"] = attributes, ["indices"] = file.Add(corners), ["material"] = 0 };
            var surface = new JObject { ["metallicFactor"] = 0, ["roughnessFactor"] = 0.8 };
            if (texture != null)
                surface["baseColorTexture"] = new JObject { ["index"] = file.Add(texture, null) };
            var bytes = file.Finish(new JArray(new JObject { ["primitives"] = new JArray(part) }), new JArray(new JObject { ["pbrMetallicRoughness"] = surface }));
            stream.Write(bytes, 0, bytes.Length);
        }
        static bool IsPicture(byte[] image) => image.Length > 3 && ((image[0] == 0x89 && image[1] == 'P') || (image[0] == 0xFF && image[1] == 0xD8));

        /// Smooth normals that break at creases: a vertex on a crease is written once per side.
        static (List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, int[] corners) Vertices(Mesh mesh)
        {
            var points = Surface.Points(mesh);
            var t = mesh.Triangles;
            var around = new List<int>[points.Length];
            var faces = new Vector3[t.Length / 3];
            for (var f = 0; f < faces.Length; f++)
            {
                faces[f] = Vector3.Cross(points[t[f * 3 + 1]] - points[t[f * 3]], points[t[f * 3 + 2]] - points[t[f * 3]]);
                for (var k = 0; k < 3; k++)
                    (around[t[f * 3 + k]] ??= new List<int>()).Add(f);
            }
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var corners = new int[t.Length];
            var written = new List<int>[points.Length];
            for (var i = 0; i < t.Length; i++)
            {
                var v = t[i];
                var own = Surface.Unit(faces[i / 3]);
                var normal = Surface.Unit(around[v].Select(f => faces[f]).Where(n => Vector3.Dot(Surface.Unit(n), own) >= Crease).Aggregate(Vector3.Zero, (a, b) => a + b));
                if (normal == Vector3.Zero)
                    normal = Vector3.UnitY;
                var same = written[v] ??= new List<int>();
                var at = same.FindIndex(w => Vector3.Dot(normals[w], normal) > 0.9999f);
                if (at < 0)
                {
                    at = same.Count;
                    same.Add(positions.Count);
                    positions.Add(points[v]);
                    normals.Add(normal);
                    if (mesh.Uvs != null)
                        uvs.Add(new Vector2(mesh.Uvs[v * 2], mesh.Uvs[v * 2 + 1]));
                }
                corners[i] = same[at];
            }
            return (positions, normals, uvs, corners);
        }
    }
}
