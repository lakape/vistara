using SkiaSharp;

namespace Vistara.Photos;

/// The pictures of web sites, for programs that cannot read them.
static class WebPicture
{
    /// More does not fit onto every graphics card.
    const long MostPixels = 64 << 20;

    /// Only the pixels go over, nothing of what else the file says.
    public static void Convert(string file, string png)
    {
        using var codec = SKCodec.Create(file);
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > MostPixels)
            throw new Problem("picture");
        using var picture = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb()));
        if (picture == null)
            throw new Problem("picture");
        using var to = File.Create(png);
        if (!picture.Encode(to, SKEncodedImageFormat.Png, 100))
            throw new Problem("picture");
    }
}
