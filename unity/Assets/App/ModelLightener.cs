using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Draco;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Vistara.Core;

namespace Vistara.App
{
    /// Turns a model that was found somewhere into one that every device can read and a headset can draw.
    static class ModelLightener
    {
        /// A home has 20 or more pieces, and a headset draws about a million triangles in time.
        const int MostTriangles = 40000;
        const int MostPicture = 1024, MostPieces = 12;

        /// The file as it is if there is nothing to do. IsLighter: something was taken away.
        public static async Task<(byte[] Glb, bool IsLighter)> Run(byte[] glb)
        {
            var file = await Task.Run(() => new ModelFile(glb));
            var isHeavy = file.Triangles > MostTriangles || file.LargestPicture > MostPicture;
            if (!file.IsPacked && file.NamesItsScene && !isHeavy && file.Pieces <= MostPieces)
                return (glb, false);
            foreach (var mesh in file.DracoMeshes)
                await Unpack(mesh);
            var model = await Task.Run(() =>
            {
                var read = file.Read();
                read.Simplify(MostTriangles);
                return read;
            });
            foreach (var (texture, image, shows) in model.Pictures.ToArray())
                model.Replace(texture, Shrink(image, shows));
            return (await Task.Run(model.Write), isHeavy);
        }

        static async Task Unpack(ModelFile.DracoMesh mesh)
        {
            var ids = new Dictionary<VertexAttribute, int> { [VertexAttribute.Position] = mesh.Position };
            if (mesh.Normal >= 0)
                ids[VertexAttribute.Normal] = mesh.Normal;
            if (mesh.Uv >= 0)
                ids[VertexAttribute.TexCoord0] = mesh.Uv;
            using var bytes = new NativeArray<byte>(mesh.Bytes, Allocator.Persistent);
            var plain = await DracoDecoder.DecodeMesh(bytes.AsReadOnly(), DecodeSettings.None, ids);
            if (plain == null)
                throw new FormatException("A mesh cannot be unpacked.");
            mesh.Positions = plain.vertices.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray();
            mesh.Normals = mesh.Normal < 0 ? null : plain.normals.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray();
            mesh.Uvs = mesh.Uv < 0 ? null : plain.uv.SelectMany(v => new[] { v.x, v.y }).ToArray();
            mesh.Triangles = plain.triangles;
            UnityEngine.Object.Destroy(plain);
        }

        /// Null for a kind of picture that the apps cannot read.
        static byte[]? Shrink(byte[] image, Model.Shows shows)
        {
            var isWebP = ModelFile.IsWebP(image);
            if (!((isWebP ? Workbench.FromWebP(image) : image) is { } plain))
                return null;
            var isColor = shows == Model.Shows.Color || shows == Model.Shows.ColorWithHoles;
            var full = new Texture2D(2, 2, TextureFormat.RGBA32, true, !isColor);
            try
            {
                if (!full.LoadImage(plain))
                    return null;
                // Of the roughness only the average is used.
                var by = Mathf.Min(1, (shows == Model.Shows.Roughness ? 64f : MostPicture) / Mathf.Max(full.width, full.height));
                if (by == 1 && !isWebP)
                    return image;
                var (width, height) = (Mathf.Max(1, Mathf.RoundToInt(full.width * by)), Mathf.Max(1, Mathf.RoundToInt(full.height * by)));
                full.filterMode = FilterMode.Trilinear;
                var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, isColor ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
                var before = RenderTexture.active;
                Graphics.Blit(full, target);
                RenderTexture.active = target;
                var small = new Texture2D(width, height, TextureFormat.RGBA32, false, !isColor);
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(target);
                var bytes = shows == Model.Shows.ColorWithHoles ? small.EncodeToPNG() : small.EncodeToJPG(90);
                UnityEngine.Object.Destroy(small);
                return bytes;
            }
            finally
            {
                UnityEngine.Object.Destroy(full);
            }
        }
    }
}