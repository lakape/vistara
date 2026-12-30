using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Vistara.Core
{
    /// A model from somewhere else as binary glTF. Unpacks it, makes it light and writes it as an ordinary file with one mesh,
    /// so every device can read it. Animations, cameras, lights and everything the apps do not draw are left out.
    public sealed class ModelFile
    {
        const string Draco = "KHR_draco_mesh_compression", Packed = "EXT_meshopt_compression", Moved = "KHR_texture_transform", WebP = "EXT_texture_webp";
        /// Deeper than this is a circle or an attack.
        const int Deepest = 64;

        readonly JObject json;
        readonly byte[] data;
        readonly Dictionary<int, byte[]> views = new Dictionary<int, byte[]>();
        readonly Dictionary<JToken, DracoMesh> packed = new Dictionary<JToken, DracoMesh>();

        /// A mesh that has to be unpacked before Read. The numbers are the ids of its attributes, or -1.
        public sealed class DracoMesh
        {
            public byte[] Bytes = Array.Empty<byte>();
            public int Position = -1, Normal = -1, Uv = -1;
            /// x, y, z and u, v one after the other, as in the file.
            public float[]? Positions, Normals, Uvs;
            public int[]? Triangles;
        }

        public IReadOnlyCollection<DracoMesh> DracoMeshes => packed.Values;
        public bool IsPacked { get; }
        /// Without it a file is still valid, but some programs then show nothing.
        public bool NamesItsScene => json["scene"] != null;
        public int Triangles { get; }
        /// Each of them is drawn on its own.
        public int Pieces { get; }
        public int LargestPicture { get; }

        public ModelFile(byte[] glb)
        {
            (json, data) = Guard(() => Chunks(glb));
            (IsPacked, Triangles, Pieces, LargestPicture) = Guard(Look);
        }

        /// A damaged file can fail anywhere. For the caller it is always the same.
        static T Guard<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (!(e is FormatException) && !(e is OutOfMemoryException))
            {
                throw new FormatException("Not a valid model.", e);
            }
        }

        static (JObject, byte[]) Chunks(byte[] glb)
        {
            if (glb.Length < 20 || BitConverter.ToUInt32(glb, 0) != 0x46546C67 || BitConverter.ToUInt32(glb, 4) != 2 || BitConverter.ToUInt32(glb, 16) != 0x4E4F534A)
                throw new FormatException("Not a binary glTF.");
            var length = BitConverter.ToInt32(glb, 12);
            using var text = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(glb, 20, length))) { MaxDepth = Deepest };
            var json = JObject.Load(text);
            var at = 20 + length;
            var bytes = Array.Empty<byte>();
            if (at + 8 <= glb.Length)
            {
                bytes = new byte[BitConverter.ToInt32(glb, at)];
                Array.Copy(glb, at + 8, bytes, 0, bytes.Length);
            }
            return (json, bytes);
        }

        (bool, int, int, int) Look()
        {
            var isPacked = List("bufferViews").Any(v => v["extensions"]?[Packed] != null);
            long triangles = 0;
            var used = Visit().ToArray();
            foreach (var (part, _) in used)
            {
                triangles += Count(part) / 3;
                if (!(part["extensions"]?[Draco] is JObject draco) || packed.ContainsKey(part))
                    continue;
                isPacked = true;
                int Id(string name) => (int?)draco["attributes"]?[name] ?? -1;
                packed[part] = new DracoMesh { Bytes = View((int)draco["bufferView"]!), Position = Id("POSITION"), Normal = Id("NORMAL"), Uv = Id(UvOf(part)) };
            }
            var pictures = Used().Select(i => ImageOf(i)).Where(b => b != null).ToArray();
            var largest = pictures.Select(b => SizeOf(b!)).DefaultIfEmpty(0).Max();
            return (isPacked || pictures.Any(b => IsWebP(b!)), (int)Math.Min(int.MaxValue, triangles), used.Length, largest);
        }

        long Count(JToken part)
        {
            var from = (int?)part["indices"] ?? (int)part["attributes"]!["POSITION"]!;
            var count = (long)List("accessors")[from]["count"]!;
            return Mode(part) == 4 ? count : Math.Max(0, count - 2) * 3;
        }

        static int Mode(JToken part) => (int?)part["mode"] ?? 4;

        JArray List(string name) => json[name] as JArray ?? new JArray();

        /// Every piece with triangles in the scene, and where it stands.
        IEnumerable<(JToken Part, Matrix4x4 Place)> Visit()
        {
            var scene = List("scenes").Count > 0 ? List("scenes")[(int?)json["scene"] ?? 0] : null;
            var nodes = List("nodes");
            var roots = scene != null ? scene["nodes"]?.Select(n => (int)n) ?? Array.Empty<int>()
                : Enumerable.Range(0, nodes.Count).Except(nodes.SelectMany(n => n["children"]?.Select(c => (int)c) ?? Array.Empty<int>()));
            var open = new Stack<(int, Matrix4x4, int)>(roots.Select(r => (r, Matrix4x4.Identity, 0)));
            var visited = 0;
            while (open.Count > 0)
            {
                var (index, above, depth) = open.Pop();
                if (depth > Deepest || ++visited > 100000)
                    throw new FormatException("The nodes are too deep or too many.");
                var node = nodes[index];
                var place = PlaceOf(node) * above;
                if (node["mesh"] != null)
                    foreach (var part in List("meshes")[(int)node["mesh"]!]["primitives"]!)
                        if (Mode(part) >= 4 && part["attributes"]?["POSITION"] != null)
                            yield return (part, place);
                foreach (var child in node["children"] ?? new JArray())
                    open.Push(((int)child, place, depth + 1));
            }
        }

        static Matrix4x4 PlaceOf(JToken node)
        {
            static float[] Numbers(JToken? from, params float[] usual) => from?.Select(n => (float)n).ToArray() ?? usual;
            if (node["matrix"] != null)
            {
                // In columns there, in rows here, and the vector stands on the other side. Both together change nothing.
                var m = Numbers(node["matrix"]);
                return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            }
            var (t, r, s) = (Numbers(node["translation"], 0, 0, 0), Numbers(node["rotation"], 0, 0, 0, 1), Numbers(node["scale"], 1, 1, 1));
            return Matrix4x4.CreateScale(s[0], s[1], s[2]) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3]))) * Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
        }

        // Data

        byte[] Buffer(int index)
        {
            var uri = (string?)List("buffers")[index]["uri"];
            return uri == null && index == 0 ? data : uri != null && uri.StartsWith("data:") ? Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1))
                : throw new FormatException("The data is not in the file.");
        }

        byte[] View(int index)
        {
            if (views.TryGetValue(index, out var known))
                return known;
            var view = List("bufferViews")[index];
            var from = view["extensions"]?[Packed] ?? view;
            var bytes = new byte[(int)from["byteLength"]!];
            Array.Copy(Buffer((int)from["buffer"]!), (int?)from["byteOffset"] ?? 0, bytes, 0, bytes.Length);
            if (from != view)
                bytes = Meshopt.Unpack(bytes, (int)from["count"]!, (int)from["byteStride"]!, (string)from["mode"]!, (string?)from["filter"] ?? "NONE");
            return views[index] = bytes;
        }

        /// All numbers of an accessor, one element after the other.
        float[] Numbers(int index, int wanted)
        {
            var accessor = List("accessors")[index];
            var count = (int)accessor["count"]!;
            var each = (string)accessor["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => throw new FormatException("Unknown type.") };
            if (each < wanted)
                throw new FormatException("Too few numbers.");
            var type = (int)accessor["componentType"]!;
            var isShare = (bool?)accessor["normalized"] == true;
            var numbers = new float[(long)count * wanted];
            if (accessor["bufferView"] != null)
            {
                var bytes = View((int)accessor["bufferView"]!);
                var stride = (int?)List("bufferViews")[(int)accessor["bufferView"]!]["byteStride"] ?? each * Width(type);
                var start = (int?)accessor["byteOffset"] ?? 0;
                for (var i = 0; i < count; i++)
                    for (var k = 0; k < wanted; k++)
                        numbers[i * wanted + k] = Number(bytes, start + i * stride + k * Width(type), type, isShare);
            }
            if (accessor["sparse"] is { } sparse)
            {
                var (where, what) = (sparse["indices"]!, sparse["values"]!);
                var (at, values) = (View((int)where["bufferView"]!), View((int)what["bufferView"]!));
                var (atType, atStart, valueStart) = ((int)where["componentType"]!, (int?)where["byteOffset"] ?? 0, (int?)what["byteOffset"] ?? 0);
                for (var i = 0; i < (int)sparse["count"]!; i++)
                    for (var k = 0; k < wanted; k++)
                        numbers[Whole(at, atStart + i * Width(atType), atType) * wanted + k] = Number(values, valueStart + (i * each + k) * Width(type), type, isShare);
            }
            return numbers;
        }

        static int Width(int type) => type switch { 5120 => 1, 5121 => 1, 5122 => 2, 5123 => 2, 5125 => 4, 5126 => 4, _ => throw new FormatException("Unknown number.") };

        static float Number(byte[] from, int at, int type, bool isShare) => type switch
        {
            5126 => BitConverter.ToSingle(from, at),
            5120 => isShare ? Math.Max(-1, (sbyte)from[at] / 127f) : (sbyte)from[at],
            5121 => isShare ? from[at] / 255f : from[at],
            5122 => isShare ? Math.Max(-1, BitConverter.ToInt16(from, at) / 32767f) : BitConverter.ToInt16(from, at),
            5123 => isShare ? BitConverter.ToUInt16(from, at) / 65535f : BitConverter.ToUInt16(from, at),
            _ => BitConverter.ToUInt32(from, at),
        };

        static int Whole(byte[] from, int at, int type) => type switch
        {
            5121 => from[at],
            5123 => BitConverter.ToUInt16(from, at),
            _ => checked((int)BitConverter.ToUInt32(from, at)),
        };

        int[] Corners(JToken part, int vertices)
        {
            int[] corners;
            if (part["indices"] == null)
                corners = Enumerable.Range(0, vertices).ToArray();
            else
            {
                var accessor = List("accessors")[(int)part["indices"]!];
                var (bytes, type, start) = (View((int)accessor["bufferView"]!), (int)accessor["componentType"]!, (int?)accessor["byteOffset"] ?? 0);
                corners = new int[(int)accessor["count"]!];
                for (var i = 0; i < corners.Length; i++)
                    corners[i] = Whole(bytes, start + i * Width(type), type);
            }
            if (Mode(part) == 4)
                return corners.Length % 3 == 0 ? corners : corners.Take(corners.Length / 3 * 3).ToArray();
            // A strip turns every second triangle, a fan has all of them at its first corner.
            var isStrip = Mode(part) == 5;
            return Enumerable.Range(0, Math.Max(0, corners.Length - 2)).SelectMany(i => new[]
            {
                corners[isStrip ? i : 0], corners[isStrip && i % 2 == 1 ? i + 2 : i + 1], corners[isStrip && i % 2 == 1 ? i + 1 : i + 2],
            }).ToArray();
        }

        // Materials

        JToken? MaterialOf(JToken part) => part["material"] == null ? null : List("materials")[(int)part["material"]!];

        /// Only the place in the picture that shows the colour.
        string UvOf(JToken part) => "TEXCOORD_" + SetOf(MaterialOf(part)?["pbrMetallicRoughness"]?["baseColorTexture"] ?? MaterialOf(part)?["normalTexture"]);

        static int SetOf(JToken? texture) => (int?)texture?["extensions"]?[Moved]?["texCoord"] ?? (int?)texture?["texCoord"] ?? 0;

        static readonly string[] Pictures = { "baseColorTexture", "metallicRoughnessTexture" };

        /// The textures that the apps draw.
        IEnumerable<int> Used() => List("materials")
            .SelectMany(m => Pictures.Select(p => m["pbrMetallicRoughness"]?[p]).Append(m["normalTexture"]))
            .Where(t => t != null).Select(t => (int)t!["index"]!).Distinct();

        /// The usual kind of picture on web sites. Unity cannot read it.
        public static bool IsWebP(byte[] picture) => picture.Length > 12 && Encoding.ASCII.GetString(picture, 0, 4) == "RIFF" && Encoding.ASCII.GetString(picture, 8, 4) == "WEBP";

        byte[]? ImageOf(int texture)
        {
            if (!(((int?)List("textures")[texture]["source"] ?? (int?)List("textures")[texture]["extensions"]?[WebP]?["source"]) is { } source))
                return null;
            var image = List("images")[source];
            if (image["bufferView"] != null)
                return View((int)image["bufferView"]!);
            var uri = (string?)image["uri"];
            return uri != null && uri.StartsWith("data:") ? Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1)) : null;
        }

        /// The longer side of a PNG or JPEG, or 0.
        static int SizeOf(byte[] image)
        {
            int Two(int at) => image[at] << 8 | image[at + 1];
            if (image.Length > 24 && image[0] == 0x89 && image[1] == 'P')
                return Math.Max(Two(16) << 16 | Two(18), Two(20) << 16 | Two(22));
            for (var at = 2; image.Length > 4 && image[0] == 0xFF && image[1] == 0xD8 && at + 9 < image.Length && image[at] == 0xFF; at += 2 + Two(at + 2))
                if (image[at + 1] >= 0xC0 && image[at + 1] <= 0xCF && image[at + 1] != 0xC4 && image[at + 1] != 0xC8 && image[at + 1] != 0xCC)
                    return Math.Max(Two(at + 5), Two(at + 7));
            return 0;
        }

        /// Everything in one place. DracoMeshes must be unpacked before.
        public Model Read() => Guard(() =>
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            var materials = new List<int>();
            foreach (var (part, place) in Visit())
            {
                var draco = packed.TryGetValue(part, out var unpacked) ? unpacked : null;
                float[]? Of(string name, float[]? plain, int count) => draco != null ? plain : part["attributes"]![name] is { } index ? Numbers((int)index, count) : null;
                var points = Of("POSITION", draco?.Positions, 3) ?? throw new FormatException("A mesh is still packed.");
                var directions = Of("NORMAL", draco?.Normals, 3);
                var set = MaterialOf(part) == null ? null : Of(UvOf(part), draco?.Uvs, 2);
                var corners = draco != null ? draco.Triangles! : Corners(part, points.Length / 3);
                var start = positions.Count;
                Matrix4x4.Invert(place, out var back);
                back = Matrix4x4.Transpose(back);
                for (var i = 0; i < points.Length / 3; i++)
                {
                    var p = Vector3.Transform(new Vector3(points[i * 3], points[i * 3 + 1], points[i * 3 + 2]), place);
                    if (float.IsNaN(p.X + p.Y + p.Z) || float.IsInfinity(p.X + p.Y + p.Z))
                        throw new FormatException("A corner is nowhere.");
                    positions.Add(p);
                    normals.Add(directions == null ? Vector3.Zero : Surface.Unit(Vector3.TransformNormal(new Vector3(directions[i * 3], directions[i * 3 + 1], directions[i * 3 + 2]), back)));
                    uvs.Add(set == null ? Vector2.Zero : new Vector2(set[i * 2], set[i * 2 + 1]));
                }
                // A mirrored piece would show its inside.
                var isMirrored = place.GetDeterminant() < 0;
                for (var i = 0; i < corners.Length; i++)
                {
                    var corner = corners[isMirrored && i % 3 != 0 ? i + (i % 3 == 1 ? 1 : -1) : i];
                    if (corner < 0 || corner >= points.Length / 3)
                        throw new FormatException("A triangle has no corner.");
                    triangles.Add(start + corner);
                }
                for (var i = 0; i < corners.Length / 3; i++)
                    materials.Add((int?)part["material"] ?? -1);
            }
            var pictures = Used().ToDictionary(t => t, t => ImageOf(t));
            return new Model(positions.ToArray(), normals.ToArray(), uvs.ToArray(), triangles.ToArray(), materials.ToArray(), List("materials"), List("textures"), List("samplers"), pictures);
        });
    }

    /// The triangles of a model with what is drawn on them.
    public sealed class Model
    {
        /// Edges sharper than this stay sharp.
        static readonly float Crease = (float)Math.Cos(50 * Math.PI / 180);

        Vector3[] positions, normals;
        Vector2[] uvs;
        int[] triangles, materials;
        readonly JArray looks, textures, samplers;
        readonly Dictionary<int, byte[]?> images;

        internal Model(Vector3[] positions, Vector3[] normals, Vector2[] uvs, int[] triangles, int[] materials, JArray looks, JArray textures, JArray samplers, Dictionary<int, byte[]?> images)
        {
            (this.positions, this.normals, this.uvs, this.triangles, this.materials) = (positions, normals, uvs, triangles, materials);
            (this.looks, this.textures, this.samplers, this.images) = (looks, textures, samplers, images);
            // A picture that nobody looks at would only add seams.
            for (var i = 0; i < triangles.Length; i++)
                if (!HasPicture(materials[i / 3]))
                    uvs[triangles[i]] = Vector2.Zero;
        }

        public int Triangles => triangles.Length / 3;

        /// Vertices and triangle indices in metres, as read from the file.
        internal (Vector3[] Positions, int[] Triangles) Geometry => (positions, triangles);

        /// What a picture of the model shows.
        public enum Shows { Color, ColorWithHoles, Relief, Roughness }

        /// PNG, JPEG or WebP files by the number of their texture. Replace them to make them smaller, WebP always. Null is left out.
        public IEnumerable<(int Texture, byte[] Image, Shows Shows)> Pictures
        {
            get
            {
                foreach (var texture in images.Keys.ToArray())
                {
                    if (!(images[texture] is { } image))
                        continue;
                    bool Is(JToken? t) => (int?)t?["index"] == texture;
                    var shows = looks.Any(l => Is(l["normalTexture"])) ? Shows.Relief
                        : looks.Any(l => Is(l["pbrMetallicRoughness"]?["metallicRoughnessTexture"])) ? Shows.Roughness
                        : looks.Any(l => Is(l["pbrMetallicRoughness"]?["baseColorTexture"]) && ((string?)l["alphaMode"] ?? "OPAQUE") != "OPAQUE") ? Shows.ColorWithHoles : Shows.Color;
                    yield return (texture, image, shows);
                }
            }
        }

        public void Replace(int texture, byte[]? image) => images[texture] = image;

        bool HasPicture(int material) => material >= 0 && (looks[material]["pbrMetallicRoughness"]?["baseColorTexture"] ?? looks[material]["normalTexture"]) != null;

        /// At most so many triangles, if the shape allows it.
        public void Simplify(int most)
        {
            if (Triangles <= most)
                return;
            var simple = new Simplifier(positions, uvs, triangles, materials);
            simple.Run(most);
            var corners = simple.Corners;
            (triangles, materials) = (new int[corners.Length], simple.Materials);
            // The old directions belong to a finer shape.
            var faces = new Vector3[corners.Length / 3];
            var around = new Dictionary<int, List<int>>();
            for (var t = 0; t < faces.Length; t++)
            {
                var a = simple.PlaceOf(corners[t * 3]);
                faces[t] = Vector3.Cross(simple.PlaceOf(corners[t * 3 + 1]) - a, simple.PlaceOf(corners[t * 3 + 2]) - a);
                for (var k = 0; k < 3; k++)
                {
                    var point = simple.PointOf(corners[t * 3 + k]);
                    if (!around.TryGetValue(point, out var list))
                        around[point] = list = new List<int>();
                    list.Add(t);
                }
            }
            var known = new Dictionary<(int, Vector3), int>();
            var (places, directions, flat) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>());
            for (var i = 0; i < corners.Length; i++)
            {
                var own = Surface.Unit(faces[i / 3]);
                var sum = Vector3.Zero;
                foreach (var t in around[simple.PointOf(corners[i])])
                    if (Vector3.Dot(Surface.Unit(faces[t]), own) >= Crease)
                        sum += faces[t];
                var normal = Surface.Unit(sum);
                var rough = new Vector3((float)Math.Round(normal.X, 2), (float)Math.Round(normal.Y, 2), (float)Math.Round(normal.Z, 2));
                if (!known.TryGetValue((corners[i], rough), out var at))
                {
                    known[(corners[i], rough)] = at = places.Count;
                    places.Add(simple.PlaceOf(corners[i]));
                    directions.Add(normal);
                    flat.Add(simple.UvOf(corners[i]));
                }
                triangles[i] = at;
            }
            (positions, normals, uvs) = (places.ToArray(), directions.ToArray(), flat.ToArray());
        }

        /// One mesh with one part per material.
        public byte[] Write()
        {
            if (triangles.Length == 0)
                throw new FormatException("Nothing to see.");
            var file = new GlbWriter();
            var parts = new JArray();
            var newLooks = new JArray();
            foreach (var group in Enumerable.Range(0, materials.Length).GroupBy(t => materials[t]).OrderBy(g => g.Key))
            {
                var known = new Dictionary<int, int>();
                var corners = group.SelectMany(t => new[] { triangles[t * 3], triangles[t * 3 + 1], triangles[t * 3 + 2] })
                    .Select(v => known.TryGetValue(v, out var at) ? at : known[v] = known.Count).ToArray();
                var used = known.OrderBy(v => v.Value).Select(v => v.Key).ToArray();
                var attributes = new JObject { ["POSITION"] = file.Add(used.Select(v => positions[v]).ToArray(), true) };
                if (used.All(v => normals[v] != Vector3.Zero))
                    attributes["NORMAL"] = file.Add(used.Select(v => normals[v]).ToArray(), false);
                if (HasPicture(group.Key))
                    attributes["TEXCOORD_0"] = file.Add(used.Select(v => uvs[v]).ToArray());
                var part = new JObject { ["attributes"] = attributes, ["indices"] = file.Add(corners) };
                if (group.Key >= 0)
                {
                    part["material"] = newLooks.Count;
                    newLooks.Add(Look(looks[group.Key], file));
                }
                parts.Add(part);
            }
            return file.Finish(new JArray(new JObject { ["primitives"] = parts }), newLooks);
        }

        /// Only what the apps draw. Names and notes of the maker stay out.
        JObject Look(JToken from, GlbWriter file)
        {
            var (look, basis) = (new JObject(), new JObject());
            foreach (var name in new[] { "alphaMode", "alphaCutoff", "doubleSided" })
                if (from[name] != null)
                    look[name] = from[name];
            foreach (var name in new[] { "baseColorFactor", "metallicFactor", "roughnessFactor" })
                if (from["pbrMetallicRoughness"]?[name] is { } value)
                    basis[name] = value;
            foreach (var name in new[] { "baseColorTexture", "metallicRoughnessTexture" })
                if (Texture(from["pbrMetallicRoughness"]?[name], file) is { } texture)
                    basis[name] = texture;
            look["pbrMetallicRoughness"] = basis;
            if (Texture(from["normalTexture"], file) is { } relief)
                look["normalTexture"] = relief;
            return look;
        }

        JObject? Texture(JToken? from, GlbWriter file)
        {
            if (from == null || !(images[(int)from["index"]!] is { } image))
                return null;
            var sampler = (int?)textures[(int)from["index"]!]["sampler"];
            var texture = new JObject { ["index"] = file.Add(image, sampler == null ? null : samplers[sampler.Value]) };
            if (from["scale"] != null)
                texture["scale"] = from["scale"];
            if (from["extensions"]?["KHR_texture_transform"] is JObject moved)
            {
                moved = (JObject)moved.DeepClone();
                moved.Remove("texCoord");
                texture["extensions"] = new JObject { ["KHR_texture_transform"] = moved };
                file.Uses("KHR_texture_transform");
            }
            return texture;
        }
    }

    /// Puts numbers and pictures into one binary glTF.
    sealed class GlbWriter
    {
        readonly MemoryStream data = new MemoryStream();
        readonly BinaryWriter numbers;
        readonly JArray views = new JArray(), accessors = new JArray(), images = new JArray(), textures = new JArray(), samplers = new JArray();
        readonly HashSet<string> extensions = new HashSet<string>();
        readonly Dictionary<(byte[], string), int> known = new Dictionary<(byte[], string), int>();

        public GlbWriter() => numbers = new BinaryWriter(data);

        public void Uses(string extension) => extensions.Add(extension);

        public int Add(Vector3[] vectors, bool hasBounds)
        {
            var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var v in vectors)
            {
                (low, high) = (Vector3.Min(low, v), Vector3.Max(high, v));
                numbers.Write(v.X);
                numbers.Write(v.Y);
                numbers.Write(v.Z);
            }
            var index = Accessor(View(34962), 5126, vectors.Length, "VEC3");
            if (hasBounds)
                (accessors[index]["min"], accessors[index]["max"]) = (new JArray(low.X, low.Y, low.Z), new JArray(high.X, high.Y, high.Z));
            return index;
        }

        public int Add(Vector2[] vectors)
        {
            foreach (var v in vectors)
            {
                numbers.Write(v.X);
                numbers.Write(v.Y);
            }
            return Accessor(View(34962), 5126, vectors.Length, "VEC2");
        }

        public int Add(int[] corners)
        {
            foreach (var corner in corners)
                numbers.Write(corner);
            return Accessor(View(34963), 5125, corners.Length, "SCALAR");
        }

        /// The number of the texture. The same picture is written once.
        public int Add(byte[] image, JToken? sampler)
        {
            var key = (image, sampler?.ToString() ?? "");
            if (known.TryGetValue(key, out var index))
                return index;
            data.Write(image, 0, image.Length);
            images.Add(new JObject { ["bufferView"] = View(null), ["mimeType"] = image[0] == 0x89 ? "image/png" : "image/jpeg" });
            var texture = new JObject { ["source"] = images.Count - 1 };
            if (sampler != null)
            {
                texture["sampler"] = samplers.Count;
                var plain = new JObject();
                foreach (var name in new[] { "magFilter", "minFilter", "wrapS", "wrapT" })
                    if (sampler[name] != null)
                        plain[name] = sampler[name];
                samplers.Add(plain);
            }
            textures.Add(texture);
            return known[key] = textures.Count - 1;
        }

        /// Everything written since the last view.
        int View(int? target)
        {
            var from = views.Count == 0 ? 0 : ((long)views.Last!["byteOffset"]! + (long)views.Last["byteLength"]! + 3) / 4 * 4;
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

        public byte[] Finish(JArray meshes, JArray materials)
        {
            var json = new JObject
            {
                ["asset"] = new JObject { ["version"] = "2.0", ["generator"] = "Vistara" },
                ["scene"] = 0,
                ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0) }),
                ["nodes"] = new JArray(new JObject { ["mesh"] = 0 }),
                ["meshes"] = meshes,
                ["bufferViews"] = views,
                ["accessors"] = accessors,
                ["buffers"] = new JArray(new JObject { ["byteLength"] = data.Length }),
            };
            foreach (var (name, list) in new[] { ("materials", materials), ("images", images), ("textures", textures), ("samplers", samplers), ("extensionsUsed", new JArray(extensions)) })
                if (list.Count > 0)
                    json[name] = list;
            var text = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            var padded = Enumerable.Repeat((byte)' ', (text.Length + 3) / 4 * 4).ToArray();
            text.CopyTo(padded, 0);

            var stream = new MemoryStream();
            using var file = new BinaryWriter(stream);
            file.Write(0x46546C67); // glTF
            file.Write(2);
            file.Write((uint)(12 + 8 + padded.Length + 8 + data.Length));
            file.Write(padded.Length);
            file.Write(0x4E4F534A); // JSON
            file.Write(padded);
            file.Write((uint)data.Length);
            file.Write(0x004E4942); // BIN
            data.WriteTo(stream);
            return stream.ToArray();
        }
    }
}
