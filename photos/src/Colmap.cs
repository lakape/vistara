using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Vistara.Photos;

/// COLMAP as a separate program. It runs in the work folder and only gets relative paths, so its files and messages hold no others.
sealed partial class Colmap(string program, string folder, CancellationToken cancel)
{
    /// The path may be the program or its folder. Without one, VISTARA_COLMAP and then PATH are searched.
    public static string? Find(string? path)
    {
        path ??= Environment.GetEnvironmentVariable("VISTARA_COLMAP");
        var name = OperatingSystem.IsWindows() ? "colmap.exe" : "colmap";
        if (!string.IsNullOrEmpty(path))
            return new[] { path, Path.Combine(path, name), Path.Combine(path, "bin", name) }.FirstOrDefault(p => File.Exists(p) && !p.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);
    }

    [GeneratedRegex(@"(?:file|image|block|view|num_reg_frames=)\s*\[?(\d+)(?:\s*/\s*(\d+))?")]
    private static partial Regex Counter();

    /// Returns what the program printed, or null if it failed. Total is needed where it only counts up.
    public string? Try(Action<double>? progress, int total, params string[] arguments)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in arguments)
            start.ArgumentList.Add(a);
        if (arguments.Length > 1)
        {
            // By default it also writes a log into a folder of its own.
            start.ArgumentList.Add("--log_target");
            start.ArgumentList.Add("stderr");
        }
        using var process = new Process { StartInfo = start };
        var text = new StringBuilder();
        void Read(object _, DataReceivedEventArgs e)
        {
            if (e.Data == null)
                return;
            lock (text)
                text.AppendLine(e.Data);
            if (progress != null && Counter().Match(e.Data) is { Success: true } match)
                progress(Math.Min(1, double.Parse(match.Groups[1].Value) / (match.Groups[2].Success ? double.Parse(match.Groups[2].Value) : total)));
        }
        process.OutputDataReceived += Read;
        process.ErrorDataReceived += Read;
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new Problem("no_colmap");
        }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (cancel.Register(() => Kill(process)))
            process.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        return process.ExitCode == 0 ? text.ToString() : null;
    }

    public string Run(Action<double>? progress, int total, params string[] arguments) =>
        Try(progress, total, arguments) ?? throw new Problem("colmap_failed", arguments[0]);

    static void Kill(Process process)
    {
        try
        {
            process.Kill(true);
        }
        catch (InvalidOperationException)
        {
            // It has just ended.
        }
    }
}

/// Fx, Fy, Cx, Cy and the 4 numbers of the OPENCV model, which are 0 once the photos are straight.
sealed record Camera(int Width, int Height, double[] Values)
{
    /// From a pixel to a direction with z = 1.
    public Vector2 Ray(double px, double py)
    {
        var (x, y) = ((px - Values[2]) / Values[0], (py - Values[3]) / Values[1]);
        if (Values.Length < 8)
            return new((float)x, (float)y);
        var (u, v) = (x, y);
        for (var i = 0; i < 50; i++)
        {
            var (k1, k2, p1, p2) = (Values[4], Values[5], Values[6], Values[7]);
            var r = u * u + v * v;
            var bend = 1 + k1 * r + k2 * r * r;
            (u, v) = ((x - 2 * p1 * u * v - p2 * (r + 2 * u * u)) / bend, (y - 2 * p2 * u * v - p1 * (r + 2 * v * v)) / bend);
        }
        return new((float)u, (float)v);
    }
}

/// Turn and Position lead from the camera, which looks along its positive Z axis with Y down, into the world.
sealed record View(string Name, Camera Camera, Quaternion Turn, Vector3 Position, int[] Points)
{
    public Vector3 Right => Vector3.Transform(Vector3.UnitX, Turn);
    public Vector3 Up => Vector3.Transform(-Vector3.UnitY, Turn);
    public Vector3 Ahead => Vector3.Transform(Vector3.UnitZ, Turn);
    public Vector3 ToCamera(Vector3 p) => Vector3.Transform(p - Position, Quaternion.Conjugate(Turn));

    public View Moved(Similarity by) => this with { Turn = Quaternion.Normalize(by.Turn * Turn), Position = by.Apply(Position) };
}

/// Camera positions and the points the photos share.
sealed record Model(IReadOnlyList<View> Views, IReadOnlyList<Vector3> Points)
{
    public Model Moved(Similarity by) => new([.. Views.Select(v => v.Moved(by))], [.. Points.Select(by.Apply)]);

    /// Reads cameras.bin, images.bin and points3D.bin. Points that are uncertain are left out.
    public static Model Read(string folder)
    {
        BinaryReader Open(string name) => new(File.OpenRead(Path.Combine(folder, name)));
        var cameras = new Dictionary<int, Camera>();
        using (var file = Open("cameras.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                var id = file.ReadInt32();
                var kind = file.ReadInt32();
                var (width, height) = ((int)file.ReadUInt64(), (int)file.ReadUInt64());
                // PINHOLE, SIMPLE_RADIAL and OPENCV are what this program asks for.
                double[] values = [.. Enumerable.Range(0, kind switch { 1 or 2 => 4, 4 => 8, _ => throw new Problem("colmap_failed", "camera") }).Select(_ => file.ReadDouble())];
                cameras[id] = new(width, height, kind == 2 ? [values[0], values[0], values[1], values[2], values[3], 0, 0, 0] : values);
            }

        var points = new List<Vector3>();
        var known = new Dictionary<long, int>();
        using (var file = Open("points3D.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                var id = file.ReadInt64();
                var place = new Vector3((float)file.ReadDouble(), (float)file.ReadDouble(), (float)file.ReadDouble());
                file.ReadBytes(3);
                var error = file.ReadDouble();
                var seen = (long)file.ReadUInt64();
                file.BaseStream.Seek(seen * 8, SeekOrigin.Current);
                if (error > 1.5 || seen < 3)
                    continue;
                known[id] = points.Count;
                points.Add(place);
            }

        var views = new List<View>();
        using (var file = Open("images.bin"))
            for (var n = file.ReadUInt64(); n > 0; n--)
            {
                file.ReadInt32();
                var (w, x, y, z) = (file.ReadDouble(), file.ReadDouble(), file.ReadDouble(), file.ReadDouble());
                var move = new Vector3((float)file.ReadDouble(), (float)file.ReadDouble(), (float)file.ReadDouble());
                var camera = cameras[file.ReadInt32()];
                var name = new StringBuilder();
                for (var c = file.ReadByte(); c != 0; c = file.ReadByte())
                    name.Append((char)c);
                var shared = new List<int>();
                for (var k = file.ReadUInt64(); k > 0; k--)
                {
                    file.BaseStream.Seek(16, SeekOrigin.Current);
                    if (known.TryGetValue(file.ReadInt64(), out var point))
                        shared.Add(point);
                }
                var turn = Quaternion.Normalize(new((float)-x, (float)-y, (float)-z, (float)w));
                views.Add(new View(name.ToString(), camera, turn, -Vector3.Transform(move, turn), [.. shared]));
            }
        return new Model([.. views.OrderBy(v => v.Name, StringComparer.Ordinal)], points);
    }

    public static int Count(string folder)
    {
        using var file = File.OpenRead(Path.Combine(folder, "images.bin"));
        return (int)new BinaryReader(file).ReadUInt64();
    }
}
