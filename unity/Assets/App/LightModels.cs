using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
        internal static async Task AddLevels(GltfImport model, string file, string cache, CancellationToken stop)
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
                    var ranges = await Aside.Run(() =>
                    {
                        if (!(Kept(kept, s => FarLevels.Read(s, places.Length)) is { } far))
                        {
                            far = FarLevels.Of(Array.ConvertAll(places, p => new System.Numerics.Vector3(p.x, p.y, p.z)),
                                uvs.Length > 0 ? Array.ConvertAll(uvs, p => new System.Numerics.Vector2(p.x, p.y)) : new System.Numerics.Vector2[places.Length], near);
                            var made = far.Write();
                            Keep(kept, s => s.Write(made, 0, made.Length));
                        }
                        if (uvs.Length > 0)
                            uvs = uvs.Concat(far.Texture.Select(p => new Vector2(p.X, p.Y))).ToArray();
                        if (normals.Length > 0)
                            normals = normals.Concat(far.Like.Select(c => normals[c])).ToArray();
                        places = places.Concat(far.Like.Select(c => places[c])).ToArray();
                        var (start, all) = (0u, far.Triangles.Prepend(near).ToArray());
                        near = all.SelectMany(l => l).ToArray();
                        return all.Select(l =>
                        {
                            var range = new MeshLodRange { indexStart = start, indexCount = (uint)l.Length };
                            start += range.indexCount;
                            return range;
                        }).ToArray();
                    }, stop);
                    // Another project can be open by now.
                    if (mesh == null || stop.IsCancellationRequested)
                        return;
                    mesh.SetVertices(places);
                    if (normals.Length > 0)
                        mesh.SetNormals(normals);
                    if (uvs.Length > 0)
                        mesh.SetUVs(0, uvs);
                    mesh.indexFormat = mesh.vertexCount > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetTriangles(near, 0, false);
                    mesh.lodCount = ranges.Length;
                    mesh.SetLods(ranges, 0);
                    mesh.lodSelectionCurve = Curve;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                // It is drawn with all of its triangles then.
                Debug.LogWarning(e);
            }
        }

        static T? Kept<T>(string file, Func<Stream, T?> read) where T : class
        {
            try
            {
                if (!File.Exists(file))
                    return null;
                using var stream = File.OpenRead(file);
                return read(stream);
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// Whole or not at all. Without a free disk it is worked out again the next time, and so is what was cut off.
        static void Keep(string file, Action<Stream> write)
        {
            try
            {
                var cache = Path.GetDirectoryName(file)!;
                // The project can be deleted by now.
                if (!Directory.Exists(Path.GetDirectoryName(cache)))
                    return;
                Directory.CreateDirectory(cache);
                using (var stream = File.Create(file + ".part"))
                    write(stream);
                File.Delete(file);
                File.Move(file + ".part", file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        /// Loads the pictures of a model in the format of the graphics chip: an eighth of the memory, and nothing to unpack the next time. Between two frames there is only the upload.
        internal sealed class Pictures : ImportAddonInstance, IDefaultImageFormatLoader
        {
            readonly string cache;
            readonly CancellationToken stop;
            public Pictures(string cache, CancellationToken stop) => (this.cache, this.stop) = (cache, stop);

            public bool IsAbleToLoad(ImageFormat format) => format == ImageFormat.Png || format == ImageFormat.Jpeg;
            public bool IsAbleToLoad(ReadOnlySpan<byte> data) => data.Length > 26 && ((data[0] == 0x89 && data[1] == 'P') || (data[0] == 0xFF && data[1] == 0xD8));
            public override bool SupportsGltfExtension(string name) => false;
            public override void Inject(GltfImportBase model) => model.AddImportAddonInstance(this);
            public override void Inject(IInstantiator instantiator) { }
            public override void Dispose() { }

            public async Task<ImageResult> LoadImage(NativeArray<byte>.ReadOnly data, bool linear, bool readable, bool mipmaps, CancellationToken _)
            {
                try
                {
                    return new ImageResult(await Load(data, linear));
                }
                catch (OperationCanceledException)
                {
                    // The reader comes to its end without the picture, and gives back what it has taken.
                    return ImageResult.Null;
                }
            }

            async Task<Texture2D> Load(NativeArray<byte>.ReadOnly data, bool linear)
            {
                stop.ThrowIfCancellationRequested();
                var (bytes, length) = (Spare.Take(data.Length), data.Length);
                NativeArray<byte>.Copy(data, bytes, length);
                // A relief would get steps, so it stays as it is.
                LightPicture? Made(LightPicture? made)
                {
                    if (made != null && !linear)
                        Keep(FileOf(bytes, length), made.Write);
                    return made;
                }
                var light = await Aside.Run(() => (linear ? null : Kept(FileOf(bytes, length), LightPicture.Kept)) ?? Made(LightPicture.Read(bytes, length, !linear)), stop);
                stop.ThrowIfCancellationRequested();
                if (light == null)
                {
                    // Rare kinds that only Unity can read, and only between two frames.
                    var plain = new Texture2D(2, 2);
                    plain.LoadImage(bytes.AsSpan(0, length));
                    var (pixels, width, height) = (plain.GetPixels32(), plain.width, plain.height);
                    UnityEngine.Object.Destroy(plain);
                    light = await Aside.Run(() => Made(LightPicture.Of(MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray(), width, height, !linear)), stop);
                    stop.ThrowIfCancellationRequested();
                }
                Spare.Give(bytes);
                var format = !light!.IsPacked ? TextureFormat.RGBA32 : light.HasAlpha ? TextureFormat.ETC2_RGBA8 : TextureFormat.ETC2_RGB;
                var picture = new Texture2D(light.Width, light.Height, format, true, linear, true) { anisoLevel = 4 };
                picture.LoadRawTextureData(light.Levels);
                picture.Apply(false, true);
                return picture;
            }

            string FileOf(byte[] bytes, int length)
            {
                using var sha = SHA256.Create();
                return Path.Combine(cache, BitConverter.ToString(sha.ComputeHash(bytes, 0, length)).Replace("-", "").ToLowerInvariant() + ".picture");
            }
        }
    }
}
