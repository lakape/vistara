using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Vistara.Editor
{
    /// unity run unity -- -executeMethod Vistara.Editor.Builds.Windows
    public static class Builds
    {
        public const string StartScene = "Assets/Headset/Start.unity";
        public const string StudioScene = "Assets/Studio/Studio.unity", HeadsetScene = "Assets/Headset/Headset.unity", PhoneScene = "Assets/Phone/Phone.unity";
        const string OpenXr = "Assets/XR";

        /// Can also draw for a headset that is connected to the computer. With VISTARA_PRETENDED_HEADSET=1 it finds one that does not exist.
        public static void Windows() => Studio(BuildTarget.StandaloneWindows64, "Windows/Vistara.exe", "win-x64", true);
        public static void MacOS() => Studio(BuildTarget.StandaloneOSX, "macOS/Vistara.app", "osx-arm64", false);
        public static void Linux() => Studio(BuildTarget.StandaloneLinux64, "Linux/Vistara.x86_64", "linux-x64", false);

        /// With the photo program, which `scripts/pack photos` makes. A Mac moves an app that was downloaded, so there it is inside of it.
        static void Studio(BuildTarget target, string path, string system, bool draws)
        {
            WithOpenXr(BuildTargetGroup.Standalone, draws, () => Build(target, path, StartScene, StudioScene, HeadsetScene));
            var from = "../photos/bin/" + system;
            if (Directory.Exists(from))
                FileUtil.ReplaceDirectory(from, Path.Combine("Build", target == BuildTarget.StandaloneOSX ? path + "/Contents/Resources" : Path.GetDirectoryName(path)!, "Photos"));
            else
                Debug.LogWarning($"Build: without the photo program, as {from} is not there.");
        }

        public static void Phone() => Android("org.vistara.app", "Phone/Vistara.apk", PhoneScene, false);

        public static void Headset() => Android("org.vistara.headset", "Headset/Vistara.apk", HeadsetScene, true);

        /// The part of the iPhone app that shows a project, as an Xcode project that `ios/unity` on a Mac turns into a library.
        /// With VISTARA_SIMULATOR=1 for the simulator.
        public static void Ios()
        {
            PlayerSettings.iOS.sdkVersion = Environment.GetEnvironmentVariable("VISTARA_SIMULATOR") == "1" ? iOSSdkVersion.SimulatorSDK : iOSSdkVersion.DeviceSDK;
            try
            {
                WithOpenXr(BuildTargetGroup.iOS, false, () => Build(BuildTarget.iOS, "iOS", PhoneScene));
            }
            finally
            {
                PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            }
        }

        static void Android(string id, string path, string scene, bool isHeadset)
        {
            var before = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
            var draws = PlayerSettings.GetGraphicsAPIs(BuildTarget.Android);
            try
            {
                // Vulkan does not work well on every phone.
                if (!isHeadset)
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, id);
                // A headset gets no model that is packed, and this is 20 MB.
                foreach (var plugin in PluginImporter.GetImporters(BuildTarget.Android).Where(p => p.assetPath.Contains("com.unity.cloud.draco")))
                    plugin.SetIncludeInBuildDelegate(_ => !isHeadset);
                // A compiler needs up to 1 GB. One for every core fills the memory of a laptop and takes longer.
                PlayerSettings.SetAdditionalIl2CppArgs("--jobs=" + Math.Max(1, Math.Min(SystemInfo.processorCount, SystemInfo.systemMemorySize / 2048)));
                WithOpenXr(BuildTargetGroup.Android, isHeadset, () => Build(BuildTarget.Android, path, scene));
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, before);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, draws);
                PlayerSettings.SetAdditionalIl2CppArgs("");
            }
        }

        static void Build(BuildTarget target, string path, params string[] scenes)
        {
            var report = BuildPipeline.BuildPlayer(scenes, "Build/" + path, target, BuildOptions.None);
            Debug.Log($"Build: {report.summary.result}, {report.summary.totalSize >> 20} MB, {report.summary.totalTime.TotalSeconds:0} s");
            if (report.summary.result != BuildResult.Succeeded)
                throw new BuildFailedException("Vistara was not built.");
        }

        static void WithOpenXr(BuildTargetGroup group, bool isOn, Action build)
        {
            try
            {
                UseOpenXr(group, isOn);
                build();
            }
            finally
            {
                ForgetOpenXr();
            }
        }

        /// Switches OpenXR on with every headset and controller the package knows. It writes a list of all of them,
        /// with settings of this computer, so that is made for each build and never committed.
        /// Without a headset everything in the list is off: the package stops every build that does not have one.
        static void UseOpenXr(BuildTargetGroup group, bool isOn)
        {
            Directory.CreateDirectory(OpenXr);
            var path = OpenXr + "/Management.asset";
            var all = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
            if (all == null)
                AssetDatabase.CreateAsset(all = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>(), path);
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, all, true);
            if (!all.HasManagerSettingsForBuildTarget(group))
                all.CreateDefaultManagerSettingsForBuildTarget(group);
            if (!isOn)
                XRPackageMetadataStore.RemoveLoader(all.ManagerSettingsForBuildTarget(group), typeof(OpenXRLoader).FullName, group);
            else if (!XRPackageMetadataStore.AssignLoader(all.ManagerSettingsForBuildTarget(group), typeof(OpenXRLoader).FullName, group))
                throw new BuildFailedException("OpenXR cannot be switched on.");

            // On a computer only the VR app looks for a headset, not the Studio.
            all.SettingsForBuildTarget(group).InitManagerOnStart = isOn && group == BuildTargetGroup.Android;

            FeatureHelpers.RefreshFeatures(group);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
            var pretends = Environment.GetEnvironmentVariable("VISTARA_PRETENDED_HEADSET") == "1";
            foreach (var feature in settings.GetFeatures<OpenXRFeature>())
            {
                var type = feature.GetType();
                var isObsolete = Attribute.IsDefined(type, typeof(ObsoleteAttribute));
                // Controllers, and what a kind of headset needs in its manifest.
                feature.enabled = isOn && !isObsolete && (type.Name.EndsWith("ControllerProfile") || Label(feature).EndsWith(" Support") || (pretends && type.Name == "MockRuntime"));
                EditorUtility.SetDirty(feature);
            }
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        static string Label(OpenXRFeature feature) => new SerializedObject(feature).FindProperty("nameUi")?.stringValue ?? "";

        static void ForgetOpenXr()
        {
            foreach (var key in EditorBuildSettings.GetConfigObjectNames().Where(n => n.Contains(".xr.")).ToArray())
                EditorBuildSettings.RemoveConfigObject(key);
            AssetDatabase.SaveAssets();
        }
    }

    /// Android copies the files of an app to the account of the user, also the key of this device and the rooms.
    /// The phone app is in the menu for sharing too.
    public sealed class Manifest : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 100;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var file = Path.Combine(path, "src/main/AndroidManifest.xml");
            var manifest = XDocument.Load(file);
            XNamespace android = "http://schemas.android.com/apk/res/android";
            var app = manifest.Root!.Element("application")!;
            app.SetAttributeValue(android + "allowBackup", "false");
            if (PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android) == "org.vistara.app")
            {
                // OpenXR writes its settings also when it is off, and with them the keyboard of the phone does not open.
                var boot = Path.Combine(path, "src/main/assets/bin/Data/boot.config");
                File.WriteAllLines(boot, File.ReadAllLines(boot).Where(l => !l.StartsWith("xr-")).ToArray());
                // A second build can start from the file of the first one.
                const string door = "org.vistara.app.Door";
                const string provider = "org.vistara.app.ExportProvider";
                app.Elements("activity").Where(a => (string?)a.Attribute(android + "name") == door).Remove();
                app.Elements("provider").Where(p => (string?)p.Attribute(android + "name") == provider).Remove();
                app.Add(new XElement("provider",
                    new XAttribute(android + "name", provider),
                    new XAttribute(android + "authorities", "org.vistara.app.export"),
                    new XAttribute(android + "exported", "false"),
                    new XAttribute(android + "grantUriPermissions", "true")));
                app.Add(new XElement("activity",
                    new XAttribute(android + "name", door),
                    new XAttribute(android + "exported", "true"),
                    new XAttribute(android + "excludeFromRecents", "true"),
                    new XAttribute(android + "theme", "@android:style/Theme.DeviceDefault.Light.Dialog.NoActionBar"),
                    new XAttribute(android + "configChanges", "orientation|screenSize|smallestScreenSize|screenLayout|keyboardHidden|uiMode|density"),
                    new XElement("intent-filter",
                        new XElement("action", new XAttribute(android + "name", "android.intent.action.SEND")),
                        new XElement("action", new XAttribute(android + "name", "android.intent.action.SEND_MULTIPLE")),
                        new XElement("category", new XAttribute(android + "name", "android.intent.category.DEFAULT")),
                        new[] { "image/*", "model/*", "application/octet-stream", "text/plain" }.Select(t => new XElement("data", new XAttribute(android + "mimeType", t))))));
            }
            manifest.Save(file);
        }
    }
}
