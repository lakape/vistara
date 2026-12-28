using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Studio;

namespace Vistara.Editor
{
    public static class Builds
    {
        /// unity run unity -- -executeMethod Vistara.Editor.Builds.Windows -quit
        public static void Windows() => Studio(BuildTarget.StandaloneWindows64, "Windows/Vistara.exe");
        public static void MacOS() => Studio(BuildTarget.StandaloneOSX, "macOS/Vistara.app");
        public static void Linux() => Studio(BuildTarget.StandaloneLinux64, "Linux/Vistara.x86_64");

        static void Studio(BuildTarget target, string path)
        {
            var report = BuildPipeline.BuildPlayer(new[] { "Assets/Studio/Studio.unity" }, "Build/" + path, target, BuildOptions.None);
            Debug.Log($"Build: {report.summary.result}, {report.summary.totalSize >> 20} MB, {report.summary.totalTime.TotalSeconds:0} s");
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
                throw new BuildFailedException("The Studio was not built.");
        }
    }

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
            Contact(pc);
            StudioScene();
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

        /// Darkens where surfaces meet. Without it furniture seems to float. Only the PC has the time for it.
        static void Contact(UniversalRenderPipelineAsset asset)
        {
            var renderer = (UniversalRendererData)asset.rendererDataList[0];
            if (renderer.rendererFeatures.Any(f => f != null && f.name == "Contact"))
                return;
            var feature = (ScriptableRendererFeature)ScriptableObject.CreateInstance("ScreenSpaceAmbientOcclusion");
            feature.name = "Contact";
            var settings = new SerializedObject(feature);
            settings.FindProperty("m_Settings.Radius").floatValue = 0.25f;
            settings.FindProperty("m_Settings.Intensity").floatValue = 1.2f;
            settings.FindProperty("m_Settings.DirectLightingStrength").floatValue = 0.35f;
            settings.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.AddObjectToAsset(feature, renderer);
            renderer.rendererFeatures.Add(feature);
            EditorUtility.SetDirty(renderer);
        }

        static void StudioScene()
        {
            var assets = Keep<AppAssets>($"{Folder}/App.asset");
            assets.surface = Material("Surface", "Universal Render Pipeline/Lit", Color.white, false);
            assets.glass = Material("Glass", "Universal Render Pipeline/Lit", new Color(0.75f, 0.87f, 0.95f, 0.18f), true);
            assets.highlight = Material("Highlight", "Universal Render Pipeline/Unlit", new Color(0.29f, 0.56f, 0.85f, 0.22f), true);
            assets.line = Material("Line", "Universal Render Pipeline/Unlit", new Color(0.35f, 0.65f, 1), false);
            assets.bulb = Material("Bulb", "Universal Render Pipeline/Unlit", new Color(1, 0.93f, 0.8f), false);
            assets.english = AssetDatabase.LoadAssetAtPath<TextAsset>("Packages/org.vistara.texts/en.json");
            assets.german = AssetDatabase.LoadAssetAtPath<TextAsset>("Packages/org.vistara.texts/de.json");
            EditorUtility.SetDirty(assets);

            var panel = Keep<PanelSettings>($"{Folder}/StudioPanel.asset");
            panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Assets/Studio/Theme.tss");
            panel.scaleMode = PanelScaleMode.ConstantPhysicalSize;
            (panel.referenceDpi, panel.fallbackDpi) = (96, 96);
            EditorUtility.SetDirty(panel);

            const string path = "Assets/Studio/Studio.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Studio").AddComponent<StudioApp>().Use(assets, panel, AssetDatabase.LoadAssetAtPath<StyleSheet>("Assets/Studio/Studio.uss"));
            EditorSceneManager.SaveScene(scene, path);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(path, true) };
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            (PlayerSettings.defaultScreenWidth, PlayerSettings.defaultScreenHeight) = (1440, 900);
        }

        static T Keep<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
                AssetDatabase.CreateAsset(asset = ScriptableObject.CreateInstance<T>(), path);
            return asset;
        }

        static UnityEngine.Material Material(string name, string shader, Color color, bool transparent)
        {
            var path = $"{Folder}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<UnityEngine.Material>(path);
            if (material == null)
                AssetDatabase.CreateAsset(material = new UnityEngine.Material(Shader.Find(shader)), path);
            material.SetColor("_BaseColor", color);
            if (transparent)
            {
                material.SetFloat("_Surface", 1);
                material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_ZWrite", 0);
                material.SetOverrideTag("RenderType", "Transparent");
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                material.renderQueue = (int)RenderQueue.Transparent;
            }
            EditorUtility.SetDirty(material);
            return material;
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
