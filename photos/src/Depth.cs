using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Vistara.Photos;

/// Guesses the depth of a single photo with Depth Anything 3 Metric. It also sees a white wall, where nothing can be matched between photos,
/// but every photo is a few percent off in its own way. DepthMap.Fit takes that out.
sealed class Network : IDisposable
{
    public const int Size = 504;
    /// The network answers for a camera with this focal length in pixels.
    const float Focal = 300;
    readonly string file;
    InferenceSession session;
    bool isOnCard;

    public static string? Find(string? path) =>
        (path ?? Environment.GetEnvironmentVariable("VISTARA_DEPTH_MODEL")) is { Length: > 0 } file ? file : null;

    public Network(string file)
    {
        this.file = file;
        OrtEnv.Instance().DisableTelemetryEvents();
        session = (OperatingSystem.IsWindows() ? OnCard() : null) ?? OnProcessor();
    }

    /// Null without a card that can do it.
    InferenceSession? OnCard()
    {
        try
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL, EnableMemoryPattern = false };
            options.AppendExecutionProvider("DML", new Dictionary<string, string> { ["performance_preference"] = "high_performance", ["device_filter"] = "gpu" });
            var made = new InferenceSession(file, options);
            isOnCard = true;
            return made;
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    InferenceSession OnProcessor()
    {
        isOnCard = false;
        try
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
            return new InferenceSession(file, options);
        }
        catch (OnnxRuntimeException)
        {
            // Its text names the path.
            throw new Problem("no_depth_model");
        }
    }

    IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(NamedOnnxValue[] input)
    {
        try
        {
            return session.Run(input);
        }
        catch (OnnxRuntimeException) when (isOnCard)
        {
            // Most likely its memory is full.
            session.Dispose();
            session = OnProcessor();
            return session.Run(input);
        }
    }

    public void Dispose() => session.Dispose();

    /// Metres, as far as the network can tell. 0 is sky.
    public float[] Estimate(Image photo, Camera camera)
    {
        var small = photo.Resize(Size, Size);
        var input = new DenseTensor<float>([1, 3, Size, Size]);
        ReadOnlySpan<float> mean = [0.485f, 0.456f, 0.406f], spread = [0.229f, 0.224f, 0.225f];
        for (var i = 0; i < Size * Size; i++)
            for (var c = 0; c < 3; c++)
                input.Buffer.Span[c * Size * Size + i] = (small.Pixels[i * 3 + c] / 255f - mean[c]) / spread[c];
        using var output = Run([NamedOnnxValue.CreateFromTensor("image", input)]);
        var depth = output.First(o => o.Name == "depth").AsEnumerable<float>().ToArray();
        var sky = output.First(o => o.Name == "sky").AsEnumerable<float>().ToArray();
        // The photo is squeezed into a square, which changes both focal lengths.
        var focal = (float)Math.Sqrt(camera.Values[0] * Size / camera.Width * camera.Values[1] * Size / camera.Height) / Focal;
        return [.. depth.Select((d, i) => sky[i] >= 0.5f || !float.IsFinite(d) ? 0 : d * focal)];
    }
}

/// Depth along the view axis for the whole photo, in a lower resolution. 0 is unknown.
sealed class DepthMap(View view, int width, int height, float[] depth)
{
    /// Cells of the grid that holds the corrections.
    const int Cell = 4;

    public View View { get; } = view;
    public int Width => width;
    public int Height => height;
    public float[] Depth { get; private set; } = depth;

    readonly float fx = (float)view.Camera.Values[0] * width / view.Camera.Width, fy = (float)view.Camera.Values[1] * height / view.Camera.Height;
    readonly float cx = (float)view.Camera.Values[2] * width / view.Camera.Width, cy = (float)view.Camera.Values[3] * height / view.Camera.Height;

    /// For a model that was turned or shifted, not scaled.
    public DepthMap Moved(Similarity by) => new(View.Moved(by), width, height, Depth);

    /// Takes the depth in any resolution of the same view.
    public static DepthMap From(View view, int width, int height, float[] depth, bool smooth)
    {
        var w = Network.Size;
        var h = (int)Math.Round((double)w * view.Camera.Height / view.Camera.Width);
        var scaled = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (sx, sy) = ((x + 0.5f) * width / w - 0.5f, (y + 0.5f) * height / h - 0.5f);
                var (nx, ny) = (Math.Clamp((int)MathF.Round(sx), 0, width - 1), Math.Clamp((int)MathF.Round(sy), 0, height - 1));
                scaled[y * w + x] = depth[ny * width + nx];
                if (!smooth || scaled[y * w + x] <= 0)
                    continue;
                var (x0, y0) = (Math.Clamp((int)MathF.Floor(sx), 0, width - 2), Math.Clamp((int)MathF.Floor(sy), 0, height - 2));
                var (u, v) = (Math.Clamp(sx - x0, 0, 1), Math.Clamp(sy - y0, 0, 1));
                var (a, b, c, d) = (depth[y0 * width + x0], depth[y0 * width + x0 + 1], depth[(y0 + 1) * width + x0], depth[(y0 + 1) * width + x0 + 1]);
                if (a > 0 && b > 0 && c > 0 && d > 0)
                    scaled[y * w + x] = (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v;
            }
        return new DepthMap(view, w, h, scaled);
    }

    /// Reads the format of COLMAP: width&height&channels& and then floats.
    public static DepthMap? FromColmap(View view, string file)
    {
        if (!File.Exists(file))
            return null;
        var bytes = File.ReadAllBytes(file);
        var at = 0;
        var sizes = new int[3];
        for (var i = 0; i < 3; i++)
            for (; at < bytes.Length && bytes[at++] is var c && c != '&';)
                sizes[i] = sizes[i] * 10 + c - '0';
        if (sizes[0] < 2 || sizes[1] < 2 || bytes.Length - at != sizes[0] * sizes[1] * 4)
            return null;
        var depth = new float[sizes[0] * sizes[1]];
        Buffer.BlockCopy(bytes, at, depth, 0, bytes.Length - at);
        return From(view, sizes[0], sizes[1], depth, false);
    }

    /// The pixel a point of the world falls on, and its depth.
    public (int X, int Y, float Depth)? Project(Vector3 point)
    {
        var p = View.ToCamera(point);
        if (p.Z <= 0.01f)
            return null;
        var (x, y) = (p.X / p.Z * fx + cx, p.Y / p.Z * fy + cy);
        return x >= 0 && y >= 0 && x < width && y < height ? ((int)x, (int)y, p.Z) : null;
    }

    public Vector3 Point(int x, int y, float depth) => View.Position + Vector3.Transform(Direction(x, y) * depth, View.Turn);

    /// With z = 1 in the camera.
    public Vector3 Direction(int x, int y) => new((x + 0.5f - cx) / fx, (y + 0.5f - cy) / fy, 1);

    /// How much larger the true depth is than the one here, from points the photo shares with others. Null if there are too few.
    public float? Factor(IReadOnlyList<Vector3> points)
    {
        var ratios = Ratios(points).Select(r => r.Ratio).ToArray();
        return ratios.Length < 12 ? null : Linear.Median(ratios);
    }

    public void Scale(float factor)
    {
        for (var i = 0; i < Depth.Length; i++)
            Depth[i] *= factor;
    }

    public IEnumerable<(int X, int Y, float Ratio)> Ratios(IReadOnlyList<Vector3> points)
    {
        foreach (var i in View.Points)
            if (Project(points[i]) is var (x, y, d) && Depth[y * width + x] > 0)
                yield return (x, y, d / Depth[y * width + x]);
    }

    /// Bends the depth smoothly towards the shared points.
    public void Fit(IReadOnlyList<Vector3> points)
    {
        var sigma = width * 0.1f / Cell;
        Bend(Ratios(points).Select(r => (r.X, r.Y, Math.Clamp(MathF.Log(r.Ratio), -0.3f, 0.3f))), sigma, 1 / (2 * MathF.PI * sigma * sigma));
    }

    /// Bends the depth towards a measured one of the same view, and takes that where both agree.
    /// Where they differ strongly, one of them sees something else, and nothing changes.
    public void Fit(float[] better)
    {
        IEnumerable<(int, int, float)> Known()
        {
            for (var i = 0; i < better.Length; i++)
                if (better[i] > 0 && Depth[i] > 0 && MathF.Log(better[i] / Depth[i]) is var off && MathF.Abs(off) < 0.08f)
                    yield return (i % width, i / width, off);
        }
        Bend(Known(), width * 0.025f / Cell, 0.02f * Cell * Cell);
        for (var i = 0; i < better.Length; i++)
            if (better[i] > 0 && Depth[i] > 0 && MathF.Abs(MathF.Log(better[i] / Depth[i])) < 0.03f)
                Depth[i] = better[i];
    }

    /// Bends the depth towards what other views say at some pixels. The shared points stay where they are.
    public void Follow(IReadOnlyList<(int X, int Y, float Off, float Weight)> wishes, IReadOnlyList<Vector3> points, float smooth) =>
        Bend(wishes.Concat(Ratios(points).Where(r => r.Ratio is > 0.9f and < 1.1f).Select(r => (r.X, r.Y, MathF.Log(r.Ratio), 2f))), width * smooth / Cell, 0.05f);

    /// Where the surface looks, in the world, for squares of so many pixels. Zero where the depth jumps or is unknown.
    public Vector3[] Normals(int step)
    {
        var (w, h) = (width / step, height / step);
        var normals = new Vector3[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (px, py) = (x * step + step / 2, y * step + step / 2);
                var (l, r, t, b) = (Math.Max(0, px - step), Math.Min(width - 1, px + step), Math.Max(0, py - step), Math.Min(height - 1, py + step));
                var (dl, dr, dt, db) = (Depth[py * width + l], Depth[py * width + r], Depth[t * width + px], Depth[b * width + px]);
                var least = MathF.Min(MathF.Min(dl, dr), MathF.Min(dt, db));
                if (least <= 0 || MathF.Max(MathF.Max(dl, dr), MathF.Max(dt, db)) > least * 1.15f)
                    continue;
                var normal = Vector3.Cross(Direction(r, py) * dr - Direction(l, py) * dl, Direction(px, b) * db - Direction(px, t) * dt);
                if (normal.Length() > 0)
                    normals[y * w + x] = Vector3.Transform(Vector3.Normalize(normal), View.Turn);
            }
        return normals;
    }

    /// Sigma counts in cells. Doubt is the weight of the wish to change nothing.
    void Bend(IEnumerable<(int X, int Y, float Off)> known, float sigma, float doubt) => Bend(known.Select(k => (k.X, k.Y, k.Off, 1f)), sigma, doubt);

    void Bend(IEnumerable<(int X, int Y, float Off, float Weight)> known, float sigma, float doubt)
    {
        var (w, h) = ((width + Cell - 1) / Cell, (height + Cell - 1) / Cell);
        var (sum, weight) = (new float[w * h], new float[w * h]);
        foreach (var (x, y, off, sure) in known)
        {
            sum[y / Cell * w + x / Cell] += off * sure;
            weight[y / Cell * w + x / Cell] += sure;
        }
        (sum, weight) = (Blur(sum, w, h, sigma), Blur(weight, w, h, sigma));
        for (var i = 0; i < sum.Length; i++)
            sum[i] /= weight[i] + doubt;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (sx, sy) = (Math.Clamp((x + 0.5f) / Cell - 0.5f, 0, w - 1.001f), Math.Clamp((y + 0.5f) / Cell - 0.5f, 0, h - 1.001f));
                var (x0, y0) = ((int)sx, (int)sy);
                var (u, v) = (sx - x0, sy - y0);
                var off = (sum[y0 * w + x0] * (1 - u) + sum[y0 * w + x0 + 1] * u) * (1 - v) + (sum[(y0 + 1) * w + x0] * (1 - u) + sum[(y0 + 1) * w + x0 + 1] * u) * v;
                Depth[y * width + x] *= MathF.Exp(off);
            }
    }

    static float[] Blur(float[] values, int w, int h, float sigma)
    {
        var reach = (int)MathF.Ceiling(sigma * 3);
        var kernel = Enumerable.Range(-reach, 2 * reach + 1).Select(i => MathF.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        var total = kernel.Sum();
        float[] Pass(float[] from, int step, int count, int line, int lines)
        {
            var to = new float[from.Length];
            for (var l = 0; l < lines; l++)
                for (var i = 0; i < count; i++)
                {
                    var sum = 0f;
                    for (var k = Math.Max(-reach, -i); k <= Math.Min(reach, count - 1 - i); k++)
                        sum += kernel[k + reach] * from[l * line + (i + k) * step];
                    to[l * line + i * step] = sum / total;
                }
            return to;
        }
        return Pass(Pass(values, 1, w, w, h), w, h, 1, w);
    }

    /// The same without the pixels where the depth jumps, as they lie on neither side, and without what is too far away.
    public float[] Clean(float far)
    {
        var clean = (float[])Depth.Clone();
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var d = Depth[y * width + x];
                if (d > far)
                    clean[y * width + x] = 0;
                foreach (var (nx, ny) in new[] { (x + 1, y), (x, y + 1), (x - 1, y), (x, y - 1) })
                    if (nx >= 0 && ny >= 0 && nx < width && ny < height && MathF.Abs(Depth[ny * width + nx] - d) > d * 0.04f)
                        clean[y * width + x] = 0;
            }
        return clean;
    }

    /// 1 where the surface faces the camera, 0 where it is seen from the side.
    public float[] Facing()
    {
        var facing = new float[Depth.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (Depth[y * width + x] <= 0)
                    continue;
                var (l, r, t, b) = (Math.Max(0, x - 1), Math.Min(width - 1, x + 1), Math.Max(0, y - 1), Math.Min(height - 1, y + 1));
                var across = Direction(r, y) * Depth[y * width + r] - Direction(l, y) * Depth[y * width + l];
                var along = Direction(x, b) * Depth[b * width + x] - Direction(x, t) * Depth[t * width + x];
                var normal = Vector3.Cross(across, along);
                var length = normal.Length() * Direction(x, y).Length();
                facing[y * width + x] = length > 0 ? MathF.Abs(Vector3.Dot(normal, Direction(x, y))) / length : 0;
            }
        return facing;
    }
}
