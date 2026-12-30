using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Vistara.App;

namespace Vistara.Studio
{
    /// What the photo program says at the end. The names are those of docs/photos.md.
    public sealed class PhotoReport
    {
        /// Null if it worked, otherwise a code, or "cancelled".
        public string? Failed;
        /// Goes into the text of the code.
        public string Detail = "";
        public string Scale = "";
        public int Photos, Placed;
        public (string Photo, string Reason, string Near)[] Left = Array.Empty<(string, string, string)>();
        public string[] Advice = Array.Empty<string>();

        /// The photos themselves are the reason, not something that is missing on this computer.
        public static bool IsFinal(string? failed) => failed is "few_photos" or "no_overlap" or "no_surface";
    }

    /// The program that turns a folder of photos into a scan. It lies beside the Studio, because it needs libraries that Unity cannot load.
    public sealed class PhotoScan
    {
        static readonly bool IsWindows = Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;
        static string Named(string program) => IsWindows ? program + ".exe" : program;

        readonly Process process;
        readonly object gate = new object();
        volatile string step = "photos";
        volatile float done;
        volatile int photo, photos;
        readonly Stopwatch since = Stopwatch.StartNew();
        PhotoReport report = new PhotoReport { Failed = "internal" };

        /// A key of the texts is "photos.step." and this.
        public string Step => step;
        public float Done => done;

        /// The steps in their order.
        static readonly string[] Steps = { "photos", "cameras", "depth", "surface", "write" };

        /// How far it is, in words: the step, the photo and the time that is left of this step.
        public string About
        {
            get
            {
                var parts = new List<string> { Texts.Get("photos.about.step", ("step", (Array.IndexOf(Steps, step) + 1).ToString(Texts.Culture)), ("steps", Steps.Length.ToString(Texts.Culture))) };
                if (photos > 0)
                    parts.Add(Texts.Get("photos.about.photo", ("photo", photo.ToString(Texts.Culture)), ("photos", photos.ToString(Texts.Culture))));
                // Before that, the first seconds would say anything.
                if (since.Elapsed.TotalSeconds is > 15 and var gone && done > 0.05f && done < 1)
                    parts.Add(gone * (1 - done) / done is var left && left < 60 ? Texts.Get("photos.about.soon") : Texts.Get("photos.about.minutes", ("minutes", Math.Ceiling(left / 60).ToString("0", Texts.Culture))));
                return string.Join(" · ", parts);
            }
        }

        /// Null if this Studio was built without it.
        public static string? Program
        {
            get
            {
                var beside = Path.Combine(Application.dataPath, Application.platform == RuntimePlatform.OSXPlayer ? "Resources" : "..", "Photos", Named("vistara-photos"));
                return new[] { Environment.GetEnvironmentVariable("VISTARA_PHOTOS"), beside }.FirstOrDefault(File.Exists);
            }
        }

        public static string ColmapName => Named("colmap");

        /// Paths of the user. Empty means that the program looks for them itself.
        public static string Colmap
        {
            get => PlayerPrefs.GetString("colmap", "");
            set => PlayerPrefs.SetString("colmap", value);
        }

        public static string DepthModel
        {
            get => PlayerPrefs.GetString("depth_model", "");
            set => PlayerPrefs.SetString("depth_model", value);
        }

        static readonly string[] Pictures = { ".jpg", ".jpeg", ".png" };

        public static string[] In(string folder) => Directory.EnumerateFiles(folder).Where(f => Pictures.Contains(Path.GetExtension(f).ToLowerInvariant())).ToArray();

        /// Where the scan of these photos grows. The same photos get the same folder, so what was stopped goes on.
        public static string Workplace(string photos)
        {
            var about = string.Join("\n", In(photos).OrderBy(f => f, StringComparer.Ordinal).Select(f => $"{f}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}"));
            using var hash = SHA256.Create();
            var name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(about)), 0, 8).Replace("-", "").ToLowerInvariant();
            return Path.Combine(Application.persistentDataPath, "photos", name);
        }

        /// Places is the folder of a scan that says where the photos were taken, if there is one.
        public PhotoScan(string program, string photos, string scan, string? places = null)
        {
            var arguments = new List<string> { photos, scan };
            if (PhotoTools.ColmapPath != "")
                arguments.AddRange(new[] { "--colmap", PhotoTools.ColmapPath });
            if (PhotoTools.DepthPath != "")
                arguments.AddRange(new[] { "--depth-model", PhotoTools.DepthPath });
            if (places != null)
                arguments.AddRange(new[] { "--places", places });
            process = new Process
            {
                StartInfo = new ProcessStartInfo(program, string.Join(" ", arguments.Select(Quoted)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            process.OutputDataReceived += (_, e) => Read(e.Data);
            // Nobody reads it, but a full pipe would stop the program.
            process.ErrorDataReceived += (_, e) => { };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        /// A path may hold blanks, and one that ends in a backslash must not swallow the closing quote.
        public static string Quoted(string text)
        {
            var end = text.Length - text.TrimEnd('\\').Length;
            return "\"" + text.Replace("\"", "\\\"") + new string('\\', end) + "\"";
        }

        void Read(string? line)
        {
            if (string.IsNullOrEmpty(line) || line![0] != '{')
                return;
            var said = JObject.Parse(line);
            if ((string?)said["step"] is { } now)
            {
                if (now != step)
                    since.Restart();
                (step, done, photo, photos) = (now, (float?)said["done"] ?? 0, (int?)said["photo"] ?? 0, (int?)said["photos"] ?? 0);
                return;
            }
            var result = (string?)said["result"];
            var next = new PhotoReport
            {
                Failed = result == "done" ? null : result == "failed" ? (string?)said["reason"] ?? "internal" : result,
                Detail = (string?)said["detail"] ?? "",
                Scale = (string?)said["scale"] ?? "",
                Photos = (int?)said["photos"] ?? 0,
                Placed = (int?)said["placed"] ?? 0,
                Left = (said["left"] ?? new JArray()).Select(l => ((string?)l["photo"] ?? "", (string?)l["reason"] ?? "", (string?)l["near"] ?? "")).ToArray(),
                Advice = (said["advice"] ?? new JArray()).Select(a => (string?)a ?? "").ToArray(),
            };
            lock (gate)
                report = next;
        }

        public Task<PhotoReport> End() => Task.Run(() =>
        {
            // Without a time it also waits for the last lines.
            process.WaitForExit();
            process.Dispose();
            lock (gate)
                return report;
        });

        /// Draws a page of a PDF or a DXF. Failed is a code, the key of its text is "photos.failed." and this. Metres is 0 if the size is not known.
        public static Task<(string? Failed, int Pages, double Metres, bool Exact)> DrawPlan(string program, string file, string picture, int page) => Task.Run(() =>
        {
            using var process = Process.Start(new ProcessStartInfo(program, $"--plan {Quoted(file)} {Quoted(picture)} --page {page}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            var line = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                process.Kill();
                return ("plan_large", 0, 0, false);
            }
            if (!line.Result.StartsWith("{"))
                return ("internal", 0, 0, false);
            var said = JObject.Parse(line.Result);
            return ((string?)said["result"] == "done" ? null : (string?)said["reason"] ?? "internal", (int?)said["pages"] ?? 0, (double?)said["metres"] ?? 0, (bool?)said["exact"] ?? false);
        });

        /// The surface of a phone scan, built again from its depth pictures. Null if that is not possible: then the one of the phone has to do.
        /// It takes seconds for a room, and the caller waits. The file is in the way of nobody and goes when the caller is done.
        public static string? FinerSurface(string scanFolder, string cache, Action<double> progress)
        {
            var made = Path.Combine(cache, "surface-" + Guid.NewGuid().ToString("N") + ".ply");
            try
            {
                if (!(Program is { } program))
                    return null;
                Directory.CreateDirectory(cache);
                using var process = Process.Start(new ProcessStartInfo(program, $"--surface {Quoted(scanFolder)} {Quoted(made)}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                })!;
                using var late = new Timer(_ =>
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                    {
                        // It has just ended.
                    }
                }, null, 600_000, Timeout.Infinite);
                var isDone = false;
                while (process.StandardOutput.ReadLine() is { } line)
                {
                    if (!line.StartsWith("{"))
                        continue;
                    var said = JObject.Parse(line);
                    isDone |= (string?)said["result"] == "done";
                    if ((double?)said["done"] is { } share)
                        progress(share);
                }
                process.WaitForExit();
                if (isDone)
                    return made;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is Newtonsoft.Json.JsonException)
            {
                // The surface of the phone is still there.
            }
            File.Delete(made);
            return null;
        }

        /// A PNG of a WebP, or null. It takes less than a second, so the caller waits.
        public static byte[]? FromWebP(byte[] picture)
        {
            var file = Path.Combine(Path.GetTempPath(), "vistara-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (!(Program is { } program))
                    return null;
                File.WriteAllBytes(file, picture);
                using var process = Process.Start(new ProcessStartInfo(program, $"--picture {Quoted(file)} {Quoted(file + ".png")}") { UseShellExecute = false, CreateNoWindow = true })!;
                if (!process.WaitForExit(20_000))
                    process.Kill();
                else if (process.ExitCode == 0)
                    return File.ReadAllBytes(file + ".png");
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception || e is InvalidOperationException)
            {
                return null;
            }
            finally
            {
                File.Delete(file);
                File.Delete(file + ".png");
            }
        }

        /// What is done by then is kept.
        public void Cancel()
        {
            try
            {
                process.StandardInput.WriteLine("cancel");
                process.StandardInput.Flush();
            }
            catch (Exception e) when (e is IOException || e is InvalidOperationException)
            {
                // It has just ended.
            }
        }
    }
}