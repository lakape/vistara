using System;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Loading;
using GLTFast.Logging;
using GLTFast.Materials;
using GLTFast.Schema;
using UnityEngine;

namespace Vistara.App
{
    /// Draws models with the same material as the rooms, so they are lit alike and a player needs no further shaders.
    /// Takes colour, roughness, metal, glass, relief and cut-out parts.
    sealed class ModelMaterials : IMaterialGenerator
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor"), BaseMap = Shader.PropertyToID("_BaseMap");
        static readonly int Smoothness = Shader.PropertyToID("_Smoothness"), Metallic = Shader.PropertyToID("_Metallic"), Cull = Shader.PropertyToID("_Cull");
        static readonly int Relief = Shader.PropertyToID("_BumpMap"), ReliefScale = Shader.PropertyToID("_BumpScale"), Cutoff = Shader.PropertyToID("_Cutoff");

        /// Nothing is mirrored in it yet, so pure metal would be black.
        const float MostMetal = 0.4f;

        readonly AppAssets assets;

        public ModelMaterials(AppAssets assets) => this.assets = assets;

        public UnityEngine.Material GetDefaultMaterial(bool pointsSupport = false) => new UnityEngine.Material(assets.surface);

        public UnityEngine.Material GenerateMaterial(MaterialBase from, IGltfReadable gltf, bool pointsSupport = false)
        {
            var mode = from.GetAlphaMode();
            var relief = from.NormalTexture is { index: >= 0 } normal ? gltf.GetTexture(normal.index) : null;
            var like = mode == MaterialBase.AlphaMode.Blend ? assets.glass
                : mode == MaterialBase.AlphaMode.Mask ? relief != null ? assets.cutRelief : assets.cut
                : relief != null ? assets.relief : assets.surface;
            var material = new UnityEngine.Material(like) { name = from.name };
            material.SetFloat(Cull, from.doubleSided ? 0 : 2);
            if (mode == MaterialBase.AlphaMode.Mask)
                material.SetFloat(Cutoff, from.alphaCutoff);
            if (relief != null && mode != MaterialBase.AlphaMode.Blend)
            {
                material.SetTexture(Relief, relief);
                material.SetFloat(ReliefScale, from.NormalTexture!.scale);
            }
            if (from.PbrMetallicRoughness is { } look)
            {
                var (roughness, metal) = look.MetallicRoughnessTexture is { index: >= 0 } both && gltf.GetTexture(both.index) is { } map ? Average(map) : (1, 1);
                // glTF counts linear, a material takes the colour as it is on the screen.
                material.SetColor(BaseColor, look.BaseColor.gamma);
                material.SetFloat(Metallic, Mathf.Min(MostMetal, look.metallicFactor * metal));
                material.SetFloat(Smoothness, (1 - look.roughnessFactor * roughness) * 0.7f);
                if (look.BaseColorTexture is { index: >= 0 } texture)
                {
                    material.SetTexture(BaseMap, gltf.GetTexture(texture.index));
                    if (texture.Extensions?.KHR_texture_transform is { } move)
                    {
                        // The relief follows. The picture stands on its head in Unity.
                        material.SetTextureScale(BaseMap, new Vector2(move.scale[0], move.scale[1]));
                        material.SetTextureOffset(BaseMap, new Vector2(move.offset[0], 1 - move.offset[1] - move.scale[1]));
                    }
                }
            }
            return material;
        }

        /// One roughness and one metal for the whole material. The picture itself lies only in the memory of the graphics card.
        static (float Roughness, float Metal) Average(Texture2D map)
        {
            const int side = 32;
            var small = RenderTexture.GetTemporary(side, side, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var before = RenderTexture.active;
            Graphics.Blit(map, small);
            RenderTexture.active = small;
            var read = new Texture2D(side, side, TextureFormat.RGBA32, false, true);
            read.ReadPixels(new Rect(0, 0, side, side), 0, 0);
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(small);
            var (roughness, metal) = (0f, 0f);
            foreach (var pixel in read.GetPixels32())
                (roughness, metal) = (roughness + pixel.g, metal + pixel.b);
            UnityEngine.Object.Destroy(read);
            return (roughness / (side * side * 255), metal / (side * side * 255));
        }

        public void SetLogger(ICodeLogger logger) { }
    }

    /// A model has everything in its own file. What it names elsewhere is not fetched, so nobody learns who opens it.
    sealed class NoDownloads : IDownloadProvider
    {
        public Task<IDownload> Request(Uri url) => Task.FromResult<IDownload>(new Refused());
        public Task<ITextureDownload> RequestTexture(Uri url, bool nonReadable) => Task.FromResult<ITextureDownload>(new Refused());

        sealed class Refused : ITextureDownload
        {
            public bool Success => false;
            public string Error => "Not in the file.";
            public byte[] Data => Array.Empty<byte>();
            public string Text => "";
            public bool? IsBinary => null;
            public Texture2D Texture => null!;
            public void Dispose() { }
        }
    }
}