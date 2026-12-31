using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Headset;
using Vistara.Phone;
using Vistara.Studio;

namespace Vistara.Editor
{
    /// Writes the settings of the project, so that they are readable here and can be made again:
    /// unity run unity -- -executeMethod Vistara.Editor.Setup.Run
    public static class Setup
    {
        const string Folder = "Assets/Settings";

        public static void Run()
        {
            PlayerSettings.companyName = "Vistara";
            PlayerSettings.productName = "Vistara";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.NotAllowed;
            foreach (var target in new[] { NamedBuildTarget.Standalone, NamedBuildTarget.Android, NamedBuildTarget.iOS })
                PlayerSettings.SetApplicationIdentifier(target, "org.vistara.app");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            // Windows checks every library at the first start, a tenth of a second each. This leaves out what nothing uses.
            PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, ManagedStrippingLevel.Low);
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.iOS.targetOSVersionString = "17.0";
            PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneOnly;
            PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.ARM64;
            PlayerSettings.statusBarHidden = false;
            Set("ProjectSettings/ProjectSettings.asset", "activeInputHandler", 1);
            Set("ProjectSettings/ProjectSettings.asset", "submitAnalytics", 0);
            EditorSettings.serializationMode = SerializationMode.ForceText;
            VersionControlSettings.mode = "Visible Meta Files";

            Directory.CreateDirectory(Folder);
            // The profiles of docs/architecture.md, from weak to strong. Beyond the distance the sun shines through every wall.
            var basic = Profile("Basic", shadows: 2048, distance: 15, cascades: 1, lights: 2, hdr: false, lampShadows: false);
            var comfort = Profile("Comfort", shadows: 2048, distance: 20, cascades: 1, lights: 4, hdr: false, lampShadows: false);
            var phone = Profile("Phone", shadows: 2048, distance: 20, cascades: 1, lights: 4, hdr: true, lampShadows: false);
            var pc = Profile("PC", shadows: 4096, distance: 25, cascades: 4, lights: 8, hdr: true, lampShadows: true);
            GraphicsSettings.defaultRenderPipeline = pc;
            Levels(("Basic", basic), ("Comfort", comfort), ("Phone", phone), ("PC", pc));
            Contact(pc);
            Letters();
            Icons();
            Scenes();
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
            // Twice as much, which is the default, lets the sun through where a wall meets the floor.
            (asset.shadowDepthBias, asset.shadowNormalBias) = (0.5f, 0.5f);
            asset.maxAdditionalLightsCount = lights;
            var hidden = new SerializedObject(asset);
            hidden.FindProperty("m_AdditionalLightShadowsSupported").boolValue = lampShadows;
            hidden.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            return asset;
        }

        /// The logo of assets/icon.svg. A phone with Android cuts the edge off and moves the mark over the ground.
        static void Icons()
        {
            Texture2D Load(string name)
            {
                var path = $"Assets/App/Icon/{name}.png";
                var file = (TextureImporter)AssetImporter.GetAtPath(path);
                (file.textureType, file.mipmapEnabled, file.alphaIsTransparency, file.textureCompression) = (TextureImporterType.GUI, false, true, TextureImporterCompression.Uncompressed);
                file.SaveAndReimport();
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { Load("Icon") }, IconKind.Any);
            Load("Logo");
            var (ground, mark, mono) = (Load("Ground"), Load("Mark"), Load("Mono"));
            // By its name, because AndroidPlatformIconKind is not there where Unity has no Android module.
            var kind = PlayerSettings.GetSupportedIconKinds(NamedBuildTarget.Android).First(k => k.ToString().StartsWith("Adaptive"));
            var icons = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, kind);
            // The third is for phones that show every icon in one colour.
            foreach (var icon in icons)
                icon.SetTextures(ground, mark, mono);
            PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, kind, icons);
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

        /// The interface has its own font: with the one inside of Unity, about 1 of 20 starts of the Studio showed no text at all.
        static void Letters()
        {
            const string path = Folder + "/Letters.asset";
            if (AssetDatabase.LoadAssetAtPath<FontAsset>(path) != null)
                return;
            var from = AssetDatabase.LoadAssetAtPath<Font>("Assets/Plugins/LiberationSans/LiberationSans.ttf");
            var font = FontAsset.CreateFontAsset(from, 56, 6, GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
            AssetDatabase.CreateAsset(font, path);
            (font.atlasTexture.name, font.material.name) = ("Letters", "Letters");
            AssetDatabase.AddObjectToAsset(font.atlasTexture, font);
            AssetDatabase.AddObjectToAsset(font.material, font);
            EditorUtility.SetDirty(font);
        }

        static void Scenes()
        {
            var assets = Keep<AppAssets>($"{Folder}/App.asset");
            assets.surface = Material("Surface", "Universal Render Pipeline/Lit", Color.white, false);
            assets.relief = Material("Relief", "Universal Render Pipeline/Lit", Color.white, false, "_NORMALMAP");
            assets.cut = Material("Cut", "Universal Render Pipeline/Lit", Color.white, false, "_ALPHATEST_ON");
            assets.cutRelief = Material("CutRelief", "Universal Render Pipeline/Lit", Color.white, false, "_ALPHATEST_ON", "_NORMALMAP");
            assets.glass = Material("Glass", "Universal Render Pipeline/Lit", new Color(0.75f, 0.87f, 0.95f, 0.18f), true);
            assets.highlight = Material("Highlight", "Universal Render Pipeline/Unlit", new Color(0.29f, 0.56f, 0.85f, 0.22f), true);
            assets.line = Material("Line", "Universal Render Pipeline/Unlit", new Color(0.35f, 0.65f, 1), false);
            assets.letters = Material("Letters", "Vistara/Letters", Color.white, false);
            assets.bulb = Material("Bulb", "Universal Render Pipeline/Unlit", new Color(1, 0.93f, 0.8f), false);
            assets.english = AssetDatabase.LoadAssetAtPath<UnityEngine.TextAsset>("Packages/org.vistara.texts/en.json");
            assets.german = AssetDatabase.LoadAssetAtPath<UnityEngine.TextAsset>("Packages/org.vistara.texts/de.json");
            EditorUtility.SetDirty(assets);

            var panel = Keep<PanelSettings>($"{Folder}/StudioPanel.asset");
            panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Assets/App/Theme.tss");
            panel.scaleMode = PanelScaleMode.ConstantPhysicalSize;
            (panel.referenceDpi, panel.fallbackDpi) = (96, 96);
            EditorUtility.SetDirty(panel);

            Scene<HeadsetApp>(Builds.HeadsetScene, assets, panel);
            Scene<StudioApp>(Builds.StudioScene, assets, panel);
            Scene<PhoneApp>(Builds.PhoneScene, assets, panel);
            var first = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Starter").AddComponent<Starter>();
            EditorSceneManager.SaveScene(first, Builds.StartScene);
            EditorBuildSettings.scenes = new[] { Builds.StartScene, Builds.StudioScene, Builds.HeadsetScene, Builds.PhoneScene }.Select(s => new EditorBuildSettingsScene(s, true)).ToArray();
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            (PlayerSettings.defaultScreenWidth, PlayerSettings.defaultScreenHeight) = (1440, 900);
        }

        static void Scene<T>(string path, AppAssets assets, PanelSettings panel) where T : Workbench
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject(typeof(T).Name).AddComponent<T>().Use(assets, panel, AssetDatabase.LoadAssetAtPath<StyleSheet>("Assets/App/Look.uss"));
            EditorSceneManager.SaveScene(scene, path);
        }

        static T Keep<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
                AssetDatabase.CreateAsset(asset = ScriptableObject.CreateInstance<T>(), path);
            return asset;
        }

        static UnityEngine.Material Material(string name, string shader, Color color, bool transparent, params string[] kinds)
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
            foreach (var kind in kinds)
                material.EnableKeyword(kind);
            if (kinds.Contains("_ALPHATEST_ON"))
            {
                material.SetFloat("_AlphaClip", 1);
                material.SetFloat("_AlphaToMask", 1);
                material.SetOverrideTag("RenderType", "TransparentCutout");
                material.renderQueue = (int)RenderQueue.AlphaTest;
            }
            // Without a picture Unity takes the keyword away when it feels like it, and a player would not have this kind of the shader.
            if (kinds.Contains("_NORMALMAP"))
                material.SetTexture("_BumpMap", Flat());
            EditorUtility.SetDirty(material);
            return material;
        }

        static Texture2D Flat()
        {
            const string path = Folder + "/Flat.asset";
            var flat = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (flat != null)
                return flat;
            flat = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            flat.SetPixels32(new[] { new Color32(128, 128, 255, 255) });
            flat.Apply();
            AssetDatabase.CreateAsset(flat, path);
            return flat;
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
            foreach (var (platform, level) in new[] { ("Android", 0), ("iPhone", 2), ("Standalone", levels.Length - 1) })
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
