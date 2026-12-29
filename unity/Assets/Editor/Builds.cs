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
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Vistara.Editor
{
    /// unity run unity -- -executeMethod Vistara.Editor.Builds.Windows -quit
    public static class Builds
    {
        public const string StudioScene = "Assets/Studio/Studio.unity", HeadsetScene = "Assets/Headset/Headset.unity";
        const string OpenXr = "Assets/XR";

        public static void Windows() => Studio(BuildTarget.StandaloneWindows64, "Windows/Vistara.exe", "win-x64");
        public static void MacOS() => Studio(BuildTarget.StandaloneOSX, "macOS/Vistara.app", "osx-arm64");
        public static void Linux() => Studio(BuildTarget.StandaloneLinux64, "Linux/Vistara.x86_64", "linux-x64");

        /// With the photo program beside it: dotnet publish photos/src -c Release -r win-x64 --self-contained -o photos/bin/win-x64
        static void Studio(BuildTarget target, string path, string system)
        {
            Build(target, path, StudioScene);
            var from = "../photos/bin/" + system;
            if (Directory.Exists(from))
                FileUtil.ReplaceDirectory(from, Path.Combine("Build", Path.GetDirectoryName(path)!, "Photos"));
            else
                Debug.LogWarning($"Build: without the photo program, as {from} is not there.");
        }

        public static void Headset()
        {
            var before = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
            try
            {
                UseOpenXr();
                // Only the Studio unpacks models, and this is 20 MB.
                foreach (var plugin in PluginImporter.GetImporters(BuildTarget.Android).Where(p => p.assetPath.Contains("com.unity.cloud.draco")))
                    plugin.SetIncludeInBuildDelegate(_ => false);
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "org.vistara.headset");
                // A compiler needs up to 1 GB. One for every core fills the memory of a laptop and takes longer.
                PlayerSettings.SetAdditionalIl2CppArgs("--jobs=" + Math.Max(1, Math.Min(SystemInfo.processorCount, SystemInfo.systemMemorySize / 2048)));
                Build(BuildTarget.Android, "Headset/Vistara.apk", HeadsetScene);
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, before);
                PlayerSettings.SetAdditionalIl2CppArgs("");
                ForgetOpenXr();
            }
        }

        static void Build(BuildTarget target, string path, string scene)
        {
            var report = BuildPipeline.BuildPlayer(new[] { scene }, "Build/" + path, target, BuildOptions.None);
            Debug.Log($"Build: {report.summary.result}, {report.summary.totalSize >> 20} MB, {report.summary.totalTime.TotalSeconds:0} s");
            if (report.summary.result != BuildResult.Succeeded)
                throw new BuildFailedException("Vistara was not built.");
        }

        /// Switches OpenXR on with every headset and controller the package knows. It writes a list of all of them,
        /// with settings of this computer, so that is made for each build and never committed.
        static void UseOpenXr()
        {
            const BuildTargetGroup group = BuildTargetGroup.Android;
            Directory.CreateDirectory(OpenXr);
            var path = OpenXr + "/Management.asset";
            var all = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
            if (all == null)
                AssetDatabase.CreateAsset(all = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>(), path);
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, all, true);
            if (!all.HasManagerSettingsForBuildTarget(group))
                all.CreateDefaultManagerSettingsForBuildTarget(group);
            if (!XRPackageMetadataStore.AssignLoader(all.ManagerSettingsForBuildTarget(group), typeof(OpenXRLoader).FullName, group))
                throw new BuildFailedException("OpenXR cannot be switched on.");

            FeatureHelpers.RefreshFeatures(group);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
            foreach (var feature in settings.GetFeatures<OpenXRFeature>())
            {
                var type = feature.GetType();
                var isObsolete = Attribute.IsDefined(type, typeof(ObsoleteAttribute));
                // Controllers, and what a kind of headset needs in its manifest.
                feature.enabled = !isObsolete && (type.Name.EndsWith("ControllerProfile") || Label(feature).EndsWith(" Support"));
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
    public sealed class NoBackup : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 100;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var file = Path.Combine(path, "src/main/AndroidManifest.xml");
            var manifest = XDocument.Load(file);
            XNamespace android = "http://schemas.android.com/apk/res/android";
            manifest.Root!.Element("application")!.SetAttributeValue(android + "allowBackup", "false");
            manifest.Save(file);
        }
    }
}
