using System.Globalization;
using System.Text.RegularExpressions;

namespace Vistara.Photos;

/// One page of a drawing as a picture. Metres is the real width of it: Exact if the file says so, otherwise a guess, or 0 if there is none.
sealed partial record PlanPage(Image Picture, double Metres, bool Exact, int Pages)
{
    /// Enough to see the lines of a whole storey, and every graphics card takes it.
    public const int Most = 4096;
    /// A larger file is no plan of a home.
    const long MostBytes = 256L << 20;
    static readonly int[] Usual = [10, 20, 25, 50, 75, 100, 125, 150, 200, 250, 500];

    /// Throws Problem if the file is no drawing. Pages start at 1.
    public static PlanPage Read(string file, int page)
    {
        if (new FileInfo(file).Length > MostBytes)
            throw new Problem("plan_large");
        var bytes = File.ReadAllBytes(file);
        return bytes.AsSpan(0, Math.Min(1024, bytes.Length)).IndexOf("%PDF-"u8) >= 0 ? Pdf.Read(bytes, page) : Dxf.Read(bytes);
    }

    /// The scale that a text names, like 1:100. Null if there is none, or several: a detail often has another one than the plan.
    internal static int? ScaleIn(string text)
    {
        var found = Scale().Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Where(Usual.Contains).Distinct().ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    [GeneratedRegex(@"(?<![\d.,:/])1\s?:\s?(\d{2,3})(?![\d:]|[.,]\d)")]
    private static partial Regex Scale();
}
