using System.Numerics;
using Vistara.Core;

namespace Vistara.Photos;

/// The files of a scan. scan.json comes last, so whatever is interrupted never looks complete.
static class ScanFolder
{
    static readonly string[] Own = ["photos", "depth", Core.Scan.Mesh];

    /// Makes room for a new scan and never touches what is not its own. Work with the same key stays, to go on with it.
    public static void Prepare(string folder, string work, string key)
    {
        if (File.Exists(Path.Combine(folder, "scan.json")))
            throw new Problem("scan_exists");
        var mark = Path.Combine(work, "key");
        var ours = File.Exists(mark);
        if (Directory.Exists(folder) && !ours && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new Problem("folder_not_empty");
        Directory.CreateDirectory(folder);
        Clean(folder);
        if (ours && File.ReadAllText(mark) != key)
            Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        File.WriteAllText(mark, key);
    }

    /// Removes a scan without scan.json.
    public static void Clean(string folder)
    {
        foreach (var path in Own.Append("scan.json.tmp").Select(o => Path.Combine(folder, o)))
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            else
                File.Delete(path);
    }

    public static void Write(string folder, string images, IReadOnlyList<DepthMap> views, Vector3[] vertices, int[] triangles, byte[] classes, Action<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.Combine(folder, "photos"));
        Directory.CreateDirectory(Path.Combine(folder, "depth"));
        var frames = new Frame[views.Count];
        var done = 0;
        Parallel.For(0, frames.Length, new ParallelOptions { CancellationToken = cancel }, i =>
        {
            var (map, view) = (views[i], views[i].View);
            var name = Path.GetFileNameWithoutExtension(view.Name);
            File.WriteAllBytes(Path.Combine(folder, "photos", name + ".jpg"), Jpeg.Strip(File.ReadAllBytes(Path.Combine(images, view.Name))));
            Image.SaveDepth(Path.Combine(folder, "depth", name + ".png"), map.Width, map.Height, map.Depth);
            // COLMAP looks along positive Z with Y down, a frame along negative Z with Y up: half a turn around X.
            var turn = Quaternion.Normalize(view.Turn * new Quaternion(1, 0, 0, 0));
            var camera = view.Camera.Values;
            frames[i] = new Frame
            {
                Photo = $"photos/{name}.jpg",
                Depth = $"depth/{name}.png",
                Position = new(view.Position.X, view.Position.Y, view.Position.Z),
                Rotation = new(turn.X, turn.Y, turn.Z, turn.W),
                Width = view.Camera.Width,
                Height = view.Camera.Height,
                Focal = new(camera[0], camera[1]),
                Center = new(camera[2], camera[3]),
            };
            progress(0.8 * Interlocked.Increment(ref done) / frames.Length);
        });

        var mesh = new Mesh([.. vertices.SelectMany(v => new[] { v.X, v.Y, v.Z })], triangles, null, classes);
        using (var file = File.Create(Path.Combine(folder, Core.Scan.Mesh)))
        {
            using var buffered = new BufferedStream(file, 1 << 20);
            Ply.Write(buffered, mesh);
            buffered.Flush();
            file.Flush(true);
        }
        progress(0.95);
        cancel.ThrowIfCancellationRequested();
        var id = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        ProjectFolder.WriteScan(folder, new Scan { Id = Rules.IsId(id) ? id : Part.NewId(), HasMesh = true, Frames = frames });
        progress(1);
    }
}
