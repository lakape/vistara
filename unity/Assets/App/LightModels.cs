using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Addons;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Vistara.Core;

namespace Vistara.App
{
    /// Makes models light enough for the graphics chip of a headset or phone. What was worked out is kept in cache/, so it takes time only once.
    public static class LightModels
    {
        /// A computer has the memory, and shows the pictures as they are.
        public static bool IsOn { get; set; } = Application.isMobilePlatform;

        /// Models with fewer triangles are drawn as they are.
        const int Few = 4000;
        /// A quarter of the triangles from twice as far away: they stay as large in the picture. A piece of 1 m has all of them up to about 2.5 m.
        static readonly UnityEngine.Mesh.LodSelectionCurve Curve = new UnityEngine.Mesh.LodSelectionCurve(1, 10);

        /// Gives the meshes of a model their triangles for the distance. The model can be seen meanwhile.
        internal static async Task AddLevels(GltfImport model, string file, string cache)
        {
            try
            {
                var meshes = model.GetMeshes();
                for (var i = 0; i < meshes.Length; i++)
                {
                    var mesh = meshes[i];
                    // Only what scans and shops usually have. Everything else stays as it is.
                    if (mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetIndexCount(0) / 3 < Few || !mesh.isReadable
                        || mesh.GetVertexAttributes().Any(a => a.attribute != VertexAttribute.Position && a.attribute != VertexAttribute.Normal && a.attribute != VertexAttribute.TexCoord0))
                        continue;
                    var (places, normals, uvs, near) = (mesh.vertices, mesh.normals, mesh.uv, mesh.triangles);
                    var kept = Path.Combine(cache, $"{Path.GetFileNameWithoutExtension(file)}-{i}.levels");
                    var far = await Task.Run(() =>
                    {
                        if (Kept(kept) is { } known && FarLevels.Read(known, places.Length) is { } read)
                            return read;
                        var made = FarLevels.Of(Array.ConvertAll(places, p => new System.Numerics.Vector3(p.x, p.y, p.z)),
                            uvs.Length > 0 ? Array.ConvertAll(uvs, p => new System.Numerics.Vector2(p.x, p.y)) : new System.Numerics.Vector2[places.Length], near);
                        Keep(kept, made.Write());
                        return made;
                    });
                    // Another project can be open by now.
                    if (mesh == null)
                        return;
                    mesh.SetVertices(places.Concat(far.Like.Select(c => places[c])).ToArray());
                    if (normals.Length > 0)
                        mesh.SetNormals(normals.Concat(far.Like.Select(c => normals[c])).ToArray());
                    if (uvs.Length > 0)
                        mesh.SetUVs(0, uvs.Concat(far.Texture.Select(p => new Vector2(p.X, p.Y))).ToArray());
                    mesh.indexFormat = mesh.vertexCount > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetTriangles(near.Concat(far.Triangles.SelectMany(l => l)).ToArray(), 0, false);
                    mesh.lodCount = far.Triangles.Count + 1;
                    var start = 0u;
                    mesh.SetLods(far.Triangles.Prepend(near).Select(l =>
                    {
                        var range = new MeshLodRange { indexStart = start, indexCount = (uint)l.Length };
                        start += range.indexCount;
                        return range;
                    }).ToArray(), 0);
                    mesh.lodSelectionCurve = Curve;
                }
            }
            catch (Exception e)
            {
                // It is drawn with all of its triangles then.
                Debug.LogWarning(e);
            }
        }
        static byte[]? Kept(string file)
        {
            try
            {
                return File.Exists(file) ? File.ReadAllBytes(file) : null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// Whole or not at all. Without a free disk it is worked out again the next time.
        static void Keep(string file, byte[] content)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var part = $"{file}.{Guid.NewGuid():N}.part";
                File.WriteAllBytes(part, content);
                if (File.Exists(file))
                    File.Delete(part);
                else
                    File.Move(part, file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        /// Loads the pictures of a model in the format of the graphics chip: an eighth of the memory, and nothing to unpack the next time.
        internal sealed class Pictures : ImportAddonInstance, IDefaultImageFormatLoader
        {
            /// Format, width and height, each with 4 bytes.
            const int Head = 12;

            readonly string cache;
            public Pictures(string cache) => this.cache = cache;

            public bool IsAbleToLoad(ImageFormat format) => format == ImageFormat.Png || format == ImageFormat.Jpeg;
            public bool IsAbleToLoad(ReadOnlySpan<byte> data) => data.Length > 26 && ((data[0] == 0x89 && data[1] == 'P') || (data[0] == 0xFF && data[1] == 0xD8));
            public override bool SupportsGltfExtension(string name) => false;
            public override void Inject(GltfImportBase model) => model.AddImportAddonInstance(this);
            public override void Inject(IInstantiator instantiator) { }
            public override void Dispose() { }

            public async Task<ImageResult> LoadImage(NativeArray<byte>.ReadOnly data, bool linear, bool readable, bool mipmaps, CancellationToken stop)
            {
                var bytes = data.ToArray();
                // A relief would get steps.
                if (linear)
                    return new ImageResult(Plain(bytes, true, true));
                var (file, kept) = await Task.Run(() =>
                {
                    using var sha = SHA256.Create();
                    var name = Path.Combine(cache, BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() + ".picture");
                    return (name, Kept(name));
                });
                if (kept != null && Unpacked(kept) is { } known)
                    return new ImageResult(known);

                var picture = Plain(bytes, false, false);
                var (width, height) = (picture.width, picture.height);
                if (width % 4 == 0 && height % 4 == 0)
                    picture.Compress(false);
                var format = picture.format;
                if (format != TextureFormat.ETC2_RGBA8 && format != TextureFormat.ETC_RGB4 && format != TextureFormat.DXT5 && format != TextureFormat.DXT1)
                {
                    picture.Apply(false, true);
                    return new ImageResult(picture);
                }
                var raw = picture.GetRawTextureData();
                UnityEngine.Object.Destroy(picture);
                var made = await Task.Run(() =>
                {
                    // Unity reads every PNG as if something shone through. Half of each block says then that nothing does.
                    var isSolid = format == TextureFormat.ETC2_RGBA8 && bytes[0] == 0x89 && bytes[25] == 2;
                    var content = new byte[Head + (isSolid ? raw.Length / 2 : raw.Length)];
                    foreach (var (number, i) in new[] { (int)(isSolid ? TextureFormat.ETC2_RGB : format), width, height }.Select((n, i) => (n, i)))
                        BitConverter.GetBytes(number).CopyTo(content, i * 4);
                    if (isSolid)
                        for (var i = 0; i < raw.Length; i += 16)
                            Buffer.BlockCopy(raw, i + 8, content, Head + i / 2, 8);
                    else
                        Buffer.BlockCopy(raw, 0, content, Head, raw.Length);
                    Keep(file, content);
                    return content;
                });
                return new ImageResult(Unpacked(made));
            }

            static Texture2D Plain(byte[] bytes, bool linear, bool isDone)
            {
                var picture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { anisoLevel = 4 };
                picture.LoadImage(bytes, isDone);
                return picture;
            }

            /// Null if the file is not whole.
            static Texture2D? Unpacked(byte[] content)
            {
                if (content.Length <= Head)
                    return null;
                var (format, width, height) = ((TextureFormat)BitConverter.ToInt32(content, 0), BitConverter.ToInt32(content, 4), BitConverter.ToInt32(content, 8));
                if (width < 1 || height < 1 || width > 8192 || height > 8192 || !SystemInfo.SupportsTextureFormat(format))
                    return null;
                var picture = new Texture2D(width, height, format, true, false) { anisoLevel = 4 };
                using var raw = new NativeArray<byte>(content, Allocator.Temp);
                try
                {
                    picture.LoadRawTextureData(raw.GetSubArray(Head, raw.Length - Head));
                }
                catch (UnityException)
                {
                    UnityEngine.Object.Destroy(picture);
                    return null;
                }
                picture.Apply(false, true);
                return picture;
            }
        }
    }
}