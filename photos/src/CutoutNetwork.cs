using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Vistara.Photos;

/// Finds the main thing in a photo with BiRefNet, whatever is behind it.
static class CutoutNetwork
{
    public const string File = "birefnet_lite_512_fp16.onnx";
    /// The version for 1024 pixels needs 7 GB of memory, this one 2 GB.
    const int Side = 512;

    /// How much of each pixel belongs to it, from 0 to 255.
    public static byte[] Cover(string folder, Image photo)
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        var small = photo.Resize(Side, Side);
        var input = new DenseTensor<float>([1, 3, Side, Side]);
        ReadOnlySpan<float> mean = [0.485f, 0.456f, 0.406f], spread = [0.229f, 0.224f, 0.225f];
        for (var i = 0; i < Side * Side; i++)
            for (var c = 0; c < 3; c++)
                input.Buffer.Span[c * Side * Side + i] = (small.Pixels[i * 3 + c] / 255f - mean[c]) / spread[c];
        float[] found;
        try
        {
            using var options = new SessionOptions { EnableCpuMemArena = false, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
            using var session = new InferenceSession(Path.Combine(folder, File), options);
            using var output = session.Run([NamedOnnxValue.CreateFromTensor("input_image", input)]);
            found = [.. output[0].AsEnumerable<float>()];
        }
        catch (OnnxRuntimeException)
        {
            // Its text names the path.
            throw new Problem("no_shape_model");
        }
        var grey = new byte[Side * Side * 3];
        for (var i = 0; i < grey.Length; i++)
            grey[i] = (byte)(255 / (1 + MathF.Exp(-found[i / 3])) + 0.5f);
        var large = new Image(Side, Side, grey).Resize(photo.Width, photo.Height).Pixels;
        return [.. Enumerable.Range(0, photo.Width * photo.Height).Select(i => large[i * 3])];
    }
}
