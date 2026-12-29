using System.Runtime.InteropServices;

namespace Vistara.Photos;

/// Draws a page with PDFium, the reader of Chromium. It is native code, which is why it runs here and not in the Studio.
static partial class Pdf
{
    const string Library = "pdfium";
    const double MetresPerPoint = 0.0254 / 72;
    const int Bgr = 2, Annotations = 1, NeedsPassword = 4;

    public static PlanPage Read(byte[] file, int number)
    {
        InitLibrary();
        var pinned = GCHandle.Alloc(file, GCHandleType.Pinned);
        nint document = 0, page = 0;
        try
        {
            document = LoadMemDocument64(pinned.AddrOfPinnedObject(), (nuint)file.Length, 0);
            if (document == 0)
                throw new Problem(GetLastError() == NeedsPassword ? "plan_password" : "plan_damaged");
            var pages = GetPageCount(document);
            if (number < 1 || number > pages || (page = LoadPage(document, number - 1)) == 0)
                throw new Problem("plan_damaged");
            double width = GetPageWidthF(page), height = GetPageHeightF(page);
            if (!(width >= 1 && height >= 1 && width < 1e6 && height < 1e6))
                throw new Problem("plan_damaged");
            var scale = PlanPage.ScaleIn(TextOf(page));
            return new PlanPage(Draw(page, width, height), width * MetresPerPoint * (scale ?? 0), scale != null, pages);
        }
        finally
        {
            if (page != 0)
                ClosePage(page);
            if (document != 0)
                CloseDocument(document);
            pinned.Free();
        }
    }

    static Image Draw(nint page, double width, double height)
    {
        var by = PlanPage.Most / Math.Max(width, height);
        var (w, h) = (Math.Max(1, (int)(width * by)), Math.Max(1, (int)(height * by)));
        var stride = (w * 3 + 3) / 4 * 4;
        var pixels = new byte[stride * h];
        // White paper.
        Array.Fill(pixels, (byte)255);
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var bitmap = CreateBitmap(w, h, Bgr, pinned.AddrOfPinnedObject(), stride);
            if (bitmap == 0)
                throw new Problem("plan_damaged");
            RenderPageBitmap(bitmap, page, 0, 0, w, h, 0, Annotations);
            DestroyBitmap(bitmap);
        }
        finally
        {
            pinned.Free();
        }
        var rgb = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                for (var c = 0; c < 3; c++)
                    rgb[(y * w + x) * 3 + c] = pixels[y * stride + x * 3 + 2 - c];
        return new Image(w, h, rgb);
    }

    static string TextOf(nint page)
    {
        var text = LoadTextPage(page);
        if (text == 0)
            return "";
        var letters = new ushort[Math.Clamp(CountChars(text), 0, 1_000_000) + 1];
        var count = GetText(text, 0, letters.Length - 1, letters);
        CloseTextPage(text);
        return new string(MemoryMarshal.Cast<ushort, char>(letters.AsSpan(0, Math.Clamp(count - 1, 0, letters.Length))));
    }

    [LibraryImport(Library, EntryPoint = "FPDF_InitLibrary")] private static partial void InitLibrary();
    [LibraryImport(Library, EntryPoint = "FPDF_GetLastError")] private static partial uint GetLastError();
    [LibraryImport(Library, EntryPoint = "FPDF_LoadMemDocument64")] private static partial nint LoadMemDocument64(nint data, nuint size, nint password);
    [LibraryImport(Library, EntryPoint = "FPDF_CloseDocument")] private static partial void CloseDocument(nint document);
    [LibraryImport(Library, EntryPoint = "FPDF_GetPageCount")] private static partial int GetPageCount(nint document);
    [LibraryImport(Library, EntryPoint = "FPDF_LoadPage")] private static partial nint LoadPage(nint document, int index);
    [LibraryImport(Library, EntryPoint = "FPDF_ClosePage")] private static partial void ClosePage(nint page);
    [LibraryImport(Library, EntryPoint = "FPDF_GetPageWidthF")] private static partial float GetPageWidthF(nint page);
    [LibraryImport(Library, EntryPoint = "FPDF_GetPageHeightF")] private static partial float GetPageHeightF(nint page);
    [LibraryImport(Library, EntryPoint = "FPDFBitmap_CreateEx")] private static partial nint CreateBitmap(int width, int height, int format, nint first, int stride);
    [LibraryImport(Library, EntryPoint = "FPDFBitmap_Destroy")] private static partial void DestroyBitmap(nint bitmap);
    [LibraryImport(Library, EntryPoint = "FPDF_RenderPageBitmap")] private static partial void RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Library, EntryPoint = "FPDFText_LoadPage")] private static partial nint LoadTextPage(nint page);
    [LibraryImport(Library, EntryPoint = "FPDFText_ClosePage")] private static partial void CloseTextPage(nint text);
    [LibraryImport(Library, EntryPoint = "FPDFText_CountChars")] private static partial int CountChars(nint text);
    [LibraryImport(Library, EntryPoint = "FPDFText_GetText")] private static partial int GetText(nint text, int start, int count, [Out] ushort[] result);
}
