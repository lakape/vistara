using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Vistara.App;

namespace Vistara.Studio
{
    /// What the photo program needs besides itself: COLMAP finds out where the photos were taken, and Depth Anything 3 fills plain walls.
    /// Whoever has them already can choose them in the settings.
    public static class PhotoTools
    {
        const string Colmap = "https://github.com/colmap/colmap/releases/download/4.2.1/";
        const string Depth = "https://huggingface.co/Heliosoph/da3metric-large-onnx/resolve/159aa982e543db46b672e196d3658f1d39a258b6/model_fp16.onnx";

        /// Windows does not let a program write anything if it lies where Unity keeps the data of the app.
        static string Folder => IsWindows
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vistara", "photo-tools")
            : Path.Combine(Application.persistentDataPath, "photo-tools");
        static string Unpacked => Path.Combine(Folder, "colmap");
        static string DepthFile => Path.Combine(Folder, "da3metric_large_fp16.onnx");

        static bool IsWindows => Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;
        static bool IsMac => Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;

        /// The driver of a graphics card from NVIDIA brings this program, also where the Studio itself draws with another card.
        static bool HasCuda => File.Exists(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"));

        /// There is none for Linux, where COLMAP comes from the distribution.
        static Parts.Part? Packed =>
            IsWindows && HasCuda ? new Parts.Part("colmap.zip", Colmap + "colmap-x64-windows-cuda.zip", 414666626, "e9c5cbd84c2ea986d2e970a2473fc2d2e6b34a2cdcf5d3df2765c319a63af881")
            : IsWindows ? new Parts.Part("colmap.zip", Colmap + "colmap-x64-windows-nocuda.zip", 127731595, "c493d88cb4a43f21afba42cb55bf786e5434a0420e73db0ba1454c5d8b3686ae")
            : IsMac ? new Parts.Part("colmap.zip", Colmap + "colmap-arm64-macos.zip", 83073913, "1fe9d65bddd61e0598f3087641cb14c4d4d4c74529e9f58911e8a5238a140a04")
            : (Parts.Part?)null;

        static bool NeedsColmap => Packed != null && ColmapPath == "" && Environment.GetEnvironmentVariable("VISTARA_COLMAP") is null or ""
            && !(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(p => p != "" && File.Exists(Path.Combine(p, PhotoScan.ColmapName)));
        static bool NeedsDepth => DepthPath == "" && Environment.GetEnvironmentVariable("VISTARA_DEPTH_MODEL") is null or "";

        static Parts Missing
        {
            get
            {
                var parts = new List<Parts.Part>();
                if (NeedsColmap)
                    parts.Add(Packed!.Value);
                if (NeedsDepth)
                    parts.Add(new Parts.Part(Path.GetFileName(DepthFile), Depth, 669065321, "aa3cd58f4033728a8078271b248a1f4622ffb0b64802d718514ffd8bddc54e0d"));
                return new Parts(Folder, parts.ToArray());
            }
        }

        /// Empty means that the photo program looks for it itself. What the user has chosen may be gone by now.
        public static string ColmapPath => File.Exists(PhotoScan.Colmap) ? PhotoScan.Colmap : Directory.Exists(Unpacked) ? Path.Combine(Unpacked, IsMac ? "COLMAP.app/Contents/MacOS" : "bin") : "";
        public static string DepthPath => File.Exists(PhotoScan.DepthModel) ? PhotoScan.DepthModel : File.Exists(DepthFile) ? DepthFile : "";

        public static bool IsReady => !NeedsColmap && !NeedsDepth;
        public static string Megabytes => (Missing.Length / 1_000_000).ToString("0", Texts.Culture);

        public static async Task Load(Action<float> progress, CancellationToken cancel)
        {
            var needsColmap = NeedsColmap;
            // Unpacking has no length of its own.
            await Missing.Load(p => progress(p * 0.97f), cancel);
            if (needsColmap)
            {
                var (packed, to, isWindows) = (Path.Combine(Folder, "colmap.zip"), Unpacked, IsWindows);
                await Task.Run(() => Unpack(packed, to, isWindows, cancel));
                File.Delete(packed);
            }
            progress(1);
        }

        static void Unpack(string packed, string to, bool isWindows, CancellationToken cancel)
        {
            var half = to + ".part";
            if (Directory.Exists(half))
                Directory.Delete(half, true);
            if (!isWindows)
            {
                // Keeps which files are programs. There is a package in the package.
                Ditto(packed, half);
                Ditto(Path.Combine(half, "COLMAP-mac.zip"), half);
                File.Delete(Path.Combine(half, "COLMAP-mac.zip"));
            }
            else
            {
                var root = Path.GetFullPath(half) + Path.DirectorySeparatorChar;
                using var zip = ZipFile.OpenRead(packed);
                // Its own tests are a third of it.
                foreach (var entry in zip.Entries.Where(e => e.Name != "" && !e.Name.EndsWith("_test.exe", StringComparison.Ordinal)))
                {
                    cancel.ThrowIfCancellationRequested();
                    var file = Path.GetFullPath(Path.Combine(half, entry.FullName));
                    if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Not a place for a file.");
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    entry.ExtractToFile(file);
                }
            }
            Directory.Move(half, to);
        }

        static void Ditto(string packed, string to)
        {
            using var ditto = Process.Start(new ProcessStartInfo("/usr/bin/ditto", $"-xk {PhotoScan.Quoted(packed)} {PhotoScan.Quoted(to)}") { UseShellExecute = false })!;
            ditto.WaitForExit();
            if (ditto.ExitCode != 0)
                throw new IOException("Not unpacked.");
        }
    }
}