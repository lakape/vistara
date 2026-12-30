using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    /// Turns the photo of a piece into a 3D model on this computer. BiRefNet cuts it out and TripoSR guesses its shape. The user loads both once.
    public static class Shapes
    {
        const string TripoSr = "https://huggingface.co/cgb/triposr-onnx-webgpu/resolve/6f63d20348a169e9a2f04bdd8c520816dd3200e0/";
        const string BiRefNet = "https://huggingface.co/studioludens/birefnet-lite-512/resolve/962e67969ec6acec9c19fab76acee4f5e22e990c/onnx/model_fp16.onnx";

        static readonly Parts.Part[] Networks =
        {
            new Parts.Part("birefnet_lite_512_fp16.onnx", BiRefNet, 98484532, "eff9216bb2f9d3f023d9c2b7196845a7485739ab1f231593633e4d2344ffc516"),
            new Parts.Part("decoder.onnx", TripoSr + "decoder.onnx", 173796, "6ff43581f1d2b46aa61764c2729a8d33985b51cb6c8088cf36ffee3fd70355eb"),
            new Parts.Part("triplane_q8.onnx", TripoSr + "triplane_q8.onnx", 885712, "7721f5a45e79e02de8c6e909c21fb8e922fd0b594038a8fc1cfefa42c79ad6d5"),
            new Parts.Part("triplane_q8.onnx.data", TripoSr + "triplane_q8.onnx.data", 483785728, "50bf9b1c1218dc2c7fb6051d0d2cb7a48a1c5f75cc86e67a9d0e09a931298e35"),
        };

        static string Folder => Path.Combine(Application.persistentDataPath, "shapes");
        static Parts All => new Parts(Folder, Networks);

        public static bool IsPossible => PhotoScan.Program != null;
        public static bool IsReady => IsPossible && All.AreThere;
        public static string Megabytes => (All.Length / 1_000_000).ToString("0", Texts.Culture);
        public static Task Load(Action<float> progress, CancellationToken cancel) => All.Load(progress, cancel);
        /// The model as a GLB, or the reason why there is none, a key of the texts is "photos.failed." and this.
        public static async Task<(byte[]? Glb, string? Failed)> Make(string photo, Vec3 size, CancellationToken cancel)
        {
            var file = Path.Combine(Path.GetTempPath(), "vistara-" + Guid.NewGuid().ToString("N") + ".glb");
            try
            {
                using var process = Process.Start(new ProcessStartInfo(PhotoScan.Program!, FormattableString.Invariant(
                    $"--piece {PhotoScan.Quoted(photo)} {PhotoScan.Quoted(file)} --size {size.X},{size.Y},{size.Z} --shape-model {PhotoScan.Quoted(Folder)}"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                })!;
                using var stop = cancel.Register(() => Kill(process));
                var said = await process.StandardOutput.ReadToEndAsync();
                await Task.Run(process.WaitForExit);
                cancel.ThrowIfCancellationRequested();
                var line = said.Split('\n').LastOrDefault(l => l.StartsWith("{"));
                if (line == null || (string?)JObject.Parse(line)["result"] != "done")
                    return (null, line == null ? "internal" : (string?)JObject.Parse(line)["reason"] ?? "internal");
                return (await Task.Run(() => File.ReadAllBytes(file)), null);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return (null, "internal");
            }
            finally
            {
                File.Delete(file);
            }
        }

        static void Kill(Process process)
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
                // It has just ended.
            }
        }
    }
}
