using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Vistara.Core
{
    /// Writes a mesh as binary glTF 2.0: one node, one material, at most one texture.
    public static class Glb
    {
        /// Edges sharper than this stay sharp.
        static readonly float Crease = (float)Math.Cos(50 * Math.PI / 180);

        /// The texture is a PNG or JPEG and needs a mesh with uvs. The model is centred on its bounding box, in metres.
        public static void Write(Stream stream, Mesh mesh, byte[]? texture = null)
        {
            if (mesh.Triangles.Length == 0)
                throw new ArgumentException("The mesh is empty.");
            if (texture != null && mesh.Uvs == null)
                throw new ArgumentException("A texture needs uvs.");
            var (positions, normals, uvs, corners) = Vertices(mesh);
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var p in positions)
                (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
            var centre = (low + high) / 2;

            using var data = new MemoryStream();
            using var numbers = new BinaryWriter(data);
            var views = new JArray();
            var accessors = new JArray();
            var attributes = new JObject();

            low = new Vector3(float.MaxValue);
            high = new Vector3(float.MinValue);
            foreach (var p in positions)
            {
                (low, high) = (Vector3.Min(low, p - centre), Vector3.Max(high, p - centre));
                Put(p - centre);
            }
            attributes["POSITION"] = Accessor(View(34962), 5126, positions.Count, "VEC3");
            accessors[0]["min"] = new JArray(low.X, low.Y, low.Z);
            accessors[0]["max"] = new JArray(high.X, high.Y, high.Z);
            foreach (var n in normals)
                Put(n);
            attributes["NORMAL"] = Accessor(View(34962), 5126, normals.Count, "VEC3");
            if (mesh.Uvs != null)
            {
                foreach (var uv in uvs)
                {
                    numbers.Write(uv.X);
                    numbers.Write(uv.Y);
                }
                attributes["TEXCOORD_0"] = Accessor(View(34962), 5126, uvs.Count, "VEC2");
            }
            foreach (var c in corners)
                numbers.Write(c);
            var indices = Accessor(View(34963), 5125, corners.Length, "SCALAR");

            var surface = new JObject { ["metallicFactor"] = 0, ["roughnessFactor"] = 0.8 };
            var json = new JObject
            {
                ["asset"] = new JObject { ["version"] = "2.0", ["generator"] = "Vistara" },
                ["scene"] = 0,
                ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0) }),
                ["nodes"] = new JArray(new JObject { ["mesh"] = 0 }),
                ["meshes"] = new JArray(new JObject
                {
                    ["primitives"] = new JArray(new JObject { ["attributes"] = attributes, ["indices"] = indices, ["material"] = 0 }),
                }),
                ["materials"] = new JArray(new JObject { ["pbrMetallicRoughness"] = surface }),
            };
            if (texture != null)
            {
                data.Write(texture, 0, texture.Length);
                json["images"] = new JArray(new JObject { ["bufferView"] = View(null), ["mimeType"] = Type(texture) });
                json["textures"] = new JArray(new JObject { ["source"] = 0 });
                surface["baseColorTexture"] = new JObject { ["index"] = 0 };
            }
            json["bufferViews"] = views;
            json["accessors"] = accessors;
            json["buffers"] = new JArray(new JObject { ["byteLength"] = data.Length });

            var text = Encoding.UTF8.GetBytes(json.ToString(Newtonsoft.Json.Formatting.None));
            Array.Resize(ref text, (text.Length + 3) / 4 * 4);
            for (var i = text.Length - 1; text[i] == 0; i--)
                text[i] = (byte)' ';
            using var file = new BinaryWriter(stream, Encoding.UTF8, true);
            file.Write(0x46546C67); // glTF
            file.Write(2);
            file.Write((uint)(12 + 8 + text.Length + 8 + data.Length));
            file.Write(text.Length);
            file.Write(0x4E4F534A); // JSON
            file.Write(text);
            file.Write((uint)data.Length);
            file.Write(0x004E4942); // BIN
            data.WriteTo(stream);

            void Put(Vector3 v)
            {
                numbers.Write(v.X);
                numbers.Write(v.Y);
                numbers.Write(v.Z);
            }

            // Everything written since the last view.
            int View(int? target)
            {
                var from = views.Count == 0 ? 0 : (long)views.Last!["byteOffset"]! + ((long)views.Last["byteLength"]! + 3) / 4 * 4;
                var view = new JObject { ["buffer"] = 0, ["byteOffset"] = from, ["byteLength"] = data.Length - from };
                if (target != null)
                    view["target"] = target;
                views.Add(view);
                while (data.Length % 4 != 0)
                    data.WriteByte(0);
                return views.Count - 1;
            }

            int Accessor(int view, int component, int count, string type)
            {
                accessors.Add(new JObject { ["bufferView"] = view, ["componentType"] = component, ["count"] = count, ["type"] = type });
                return accessors.Count - 1;
            }
        }

        static string Type(byte[] image) =>
            image.Length > 3 && image[0] == 0x89 && image[1] == 'P' ? "image/png"
            : image.Length > 3 && image[0] == 0xFF && image[1] == 0xD8 ? "image/jpeg"
            : throw new ArgumentException("The texture is neither PNG nor JPEG.");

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
