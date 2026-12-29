using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Vistara.Photos;

/// Guesses the whole shape of a thing from one photo with TripoSR: how dense every place in a cube is, and its colour.
///
/// The camera looks along negative z from (0, 0, Away), y is up, and the cube reaches from -Reach to Reach.
sealed class ShapeNetwork : IDisposable
{
    public const int Side = 512;
    public const float Reach = 0.87f, Away = 1.9f;
    /// How much of the photo the longer side of the thing fills.
    public const double Fills = 0.85;
    /// Half of the photo, one metre in front of the camera, which sees 40 degrees.
    public static readonly float Slope = MathF.Tan(20 * MathF.PI / 180);
    /// More than this is inside.
    public const float Dense = 25;

    const int Cells = 64, Channels = 40, AtOnce = 1 << 16;
    readonly InferenceSession decoder;
    readonly float[] planes;

    /// The photo has its thing on grey, 3 values from 0 to 1 per pixel.
    public ShapeNetwork(string folder, float[] photo)
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        try
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
            using (var encoder = new InferenceSession(Path.Combine(folder, "triplane_q8.onnx"), options))
            {
                var input = new DenseTensor<float>([1, 3, Side, Side]);
                for (var i = 0; i < Side * Side; i++)
                    for (var c = 0; c < 3; c++)
                        input.Buffer.Span[c * Side * Side + i] = photo[i * 3 + c];
                using var output = encoder.Run([NamedOnnxValue.CreateFromTensor("image", input)]);
                planes = [.. output[0].AsEnumerable<float>()];
            }
            decoder = new InferenceSession(Path.Combine(folder, "decoder.onnx"), options);
        }
        catch (OnnxRuntimeException)
        {
            // Its text names the path.
            throw new Problem("no_shape_model");
        }
    }

    public void Dispose() => decoder.Dispose();

    public (float[] Density, Vector3[] Colors) Ask(IReadOnlyList<Vector3> points, CancellationToken cancel)
    {
        var (density, colors) = (new float[points.Count], new Vector3[points.Count]);
        for (var from = 0; from < points.Count; from += AtOnce)
        {
            cancel.ThrowIfCancellationRequested();
            var count = Math.Min(AtOnce, points.Count - from);
            var features = new float[count * 3 * Channels];
            Parallel.For(0, count, i =>
            {
                // The network has x to the camera and z up.
                var p = points[from + i] / Reach;
                var into = features.AsSpan(i * 3 * Channels, 3 * Channels);
                Sample(0, p.Z, p.X, into);
                Sample(1, p.Z, p.Y, into[Channels..]);
                Sample(2, p.X, p.Y, into[(2 * Channels)..]);
            });
            using var output = decoder.Run([NamedOnnxValue.CreateFromTensor("features", new DenseTensor<float>(features, [count, 3 * Channels]))]);
            var (d, c) = (output.First(o => o.Name == "density").AsTensor<float>().ToArray(), output.First(o => o.Name == "color").AsTensor<float>().ToArray());
            for (var i = 0; i < count; i++)
                (density[from + i], colors[from + i]) = (d[i], new Vector3(c[i * 3], c[i * 3 + 1], c[i * 3 + 2]));
        }
        return (density, colors);
    }

    /// Between the 4 nearest cells of a plane. Outside of it is nothing.
    void Sample(int plane, float a, float b, Span<float> into)
    {
        var (x, y) = (((a + 1) * Cells - 1) / 2, ((b + 1) * Cells - 1) / 2);
        var (x0, y0) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
        for (var k = 0; k < 4; k++)
        {
            var (u, v) = (x0 + (k & 1), y0 + (k >> 1));
            if (u < 0 || v < 0 || u >= Cells || v >= Cells)
                continue;
            var share = (1 - MathF.Abs(x - u)) * (1 - MathF.Abs(y - v));
            for (var c = 0; c < Channels; c++)
                into[c] += share * planes[((plane * Channels + c) * Cells + v) * Cells + u];
        }
    }
}
