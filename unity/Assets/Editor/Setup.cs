using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Vistara.Editor
{
    /// Writes the settings of the project, so that they are readable here and can be made again:
    /// unity run unity -- -executeMethod Vistara.Editor.Setup.Run -quit
    public static class Setup
    {
        const string Folder = "Assets/Settings";

        public static void Run()
        {
            PlayerSettings.companyName = "Vistara";
            PlayerSettings.productName = "Vistara";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.NotAllowed;
            foreach (var target in new[] { NamedBuildTarget.Standalone, NamedBuildTarget.Android })
                PlayerSettings.SetApplicationIdentifier(target, "org.vistara.app");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            Set("ProjectSettings/ProjectSettings.asset", "activeInputHandler", 1);
            Set("ProjectSettings/ProjectSettings.asset", "submitAnalytics", 0);
            EditorSettings.serializationMode = SerializationMode.ForceText;
            VersionControlSettings.mode = "Visible Meta Files";

            Directory.CreateDirectory(Folder);
            // The profiles of docs/architecture.md, from weak to strong.
            var basic = Profile("Basic", shadows: 1024, distance: 6, cascades: 1, lights: 2, hdr: false, lampShadows: false);
            var comfort = Profile("Comfort", shadows: 2048, distance: 8, cascades: 1, lights: 4, hdr: false, lampShadows: false);
            var pc = Profile("PC", shadows: 4096, distance: 25, cascades: 4, lights: 8, hdr: true, lampShadows: true);
            GraphicsSettings.defaultRenderPipeline = pc;
            Levels(("Basic", basic), ("Comfort", comfort), ("PC", pc));
            AssetDatabase.SaveAssets();
            Debug.Log("Setup: done");
        }

        static UniversalRenderPipelineAsset Profile(string name, int shadows, float distance, int cascades, int lights, bool hdr, bool lampShadows)
        {
            var path = $"{Folder}/{name}.asset";
            var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
            if (asset == null)
            {
                var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(renderer, $"{Folder}/{name}Renderer.asset");
                asset = UniversalRenderPipelineAsset.Create(renderer);
                AssetDatabase.CreateAsset(asset, path);
            }
            asset.msaaSampleCount = 4;
            asset.supportsHDR = hdr;
            asset.supportsCameraDepthTexture = false;
            asset.supportsCameraOpaqueTexture = false;
            asset.shadowDistance = distance;
            asset.shadowCascadeCount = cascades;
            asset.mainLightShadowmapResolution = shadows;
            asset.maxAdditionalLightsCount = lights;
            var hidden = new SerializedObject(asset);
            hidden.FindProperty("m_AdditionalLightShadowsSupported").boolValue = lampShadows;
            hidden.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            return asset;
        }

        static void Levels(params (string Name, RenderPipelineAsset Asset)[] levels)
        {
            var settings = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset").First());
            var list = settings.FindProperty("m_QualitySettings");
            list.arraySize = levels.Length;
            for (var i = 0; i < levels.Length; i++)
            {
                var level = list.GetArrayElementAtIndex(i);
                level.FindPropertyRelative("name").stringValue = levels[i].Name;
                level.FindPropertyRelative("customRenderPipeline").objectReferenceValue = levels[i].Asset;
                level.FindPropertyRelative("vSyncCount").intValue = levels[i].Name == "PC" ? 1 : 0;
            }
            settings.FindProperty("m_CurrentQuality").intValue = levels.Length - 1;
            var defaults = settings.FindProperty("m_PerPlatformDefaultQuality");
            defaults.ClearArray();
            foreach (var (platform, level) in new[] { ("Android", 0), ("Standalone", levels.Length - 1) })
            {
                defaults.InsertArrayElementAtIndex(0);
                defaults.GetArrayElementAtIndex(0).FindPropertyRelative("first").stringValue = platform;
                defaults.GetArrayElementAtIndex(0).FindPropertyRelative("second").intValue = level;
            }
            settings.ApplyModifiedPropertiesWithoutUndo();
        }

        static void Set(string file, string name, int value)
        {
            var settings = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath(file).First());
            var property = settings.FindProperty(name);
            if (property.propertyType == SerializedPropertyType.Boolean)
                property.boolValue = value != 0;
            else
                property.intValue = value;
            settings.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
