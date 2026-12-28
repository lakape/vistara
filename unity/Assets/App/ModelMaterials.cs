using GLTFast;
using GLTFast.Logging;
using GLTFast.Materials;
using GLTFast.Schema;
using UnityEngine;

namespace Vistara.App
{
    /// Draws models with the same material as the rooms, so they are lit alike and a player needs no further shaders.
    /// Takes colour, roughness, metal and glass. Normal maps and cut-out textures are left out.
    sealed class ModelMaterials : IMaterialGenerator
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor"), BaseMap = Shader.PropertyToID("_BaseMap");
        static readonly int Smoothness = Shader.PropertyToID("_Smoothness"), Metallic = Shader.PropertyToID("_Metallic"), Cull = Shader.PropertyToID("_Cull");

        readonly AppAssets assets;

        public ModelMaterials(AppAssets assets) => this.assets = assets;

        public UnityEngine.Material GetDefaultMaterial(bool pointsSupport = false) => new UnityEngine.Material(assets.surface);

        public UnityEngine.Material GenerateMaterial(MaterialBase from, IGltfReadable gltf, bool pointsSupport = false)
        {
            var isClear = from.GetAlphaMode() == MaterialBase.AlphaMode.Blend;
            var material = new UnityEngine.Material(isClear ? assets.glass : assets.surface) { name = from.name };
            material.SetFloat(Cull, from.doubleSided ? 0 : 2);
            if (from.PbrMetallicRoughness is { } look)
            {
                // glTF counts linear, a material takes the colour as it is on the screen.
                material.SetColor(BaseColor, look.BaseColor.gamma);
                material.SetFloat(Metallic, look.metallicFactor);
                material.SetFloat(Smoothness, (1 - look.roughnessFactor) * 0.7f);
                if (look.BaseColorTexture is { index: >= 0 } texture)
                    material.SetTexture(BaseMap, gltf.GetTexture(texture.index));
            }
            return material;
        }

        public void SetLogger(ICodeLogger logger) { }
    }
}
