using System.Globalization;
using System.Text;
using Vistara.Photos;
using Xunit;

/// A plan that comes out in the wrong size makes every measure in the home wrong without anybody noticing.
public sealed class PlanTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    PlanPage Read(byte[] file, int page = 1)
    {
        File.WriteAllBytes(Path.Combine(dir, "plan"), file);
        return PlanPage.Read(Path.Combine(dir, "plan"), page);
    }

    static bool IsDark(PlanPage plan, double x, double y) => plan.Picture.Pixels[((int)(y * plan.Picture.Height) * plan.Picture.Width + (int)(x * plan.Picture.Width)) * 3] < 128;

    /// A4 across with a line down the middle, once for each text.
    static byte[] PdfWith(params string[] texts)
    {
        var file = new StringBuilder("%PDF-1.4\n1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj\n");
        file.Append(CultureInfo.InvariantCulture, $"2 0 obj <</Type/Pages/Count {texts.Length}/Kids[{string.Join(" ", texts.Select((_, i) => $"{10 + 2 * i} 0 R"))}]>> endobj\n3 0 obj <</Type/Font/Subtype/Type1/BaseFont/Helvetica>> endobj\n");
        for (var i = 0; i < texts.Length; i++)
        {
            var drawing = $"4 w 420.945 100 m 420.945 500 l S BT /F 12 Tf 40 40 Td ({texts[i]}) Tj ET";
            file.Append(CultureInfo.InvariantCulture, $"{10 + 2 * i} 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 841.89 595.28]/Resources<</Font<</F 3 0 R>>>>/Contents {11 + 2 * i} 0 R>> endobj\n");
            file.Append(CultureInfo.InvariantCulture, $"{11 + 2 * i} 0 obj <</Length {drawing.Length}>> stream\n{drawing}\nendstream endobj\n");
        }
        return Encoding.Latin1.GetBytes(file.Append("trailer <</Root 1 0 R>>\n%%EOF\n").ToString());
    }

    [Fact]
    public void The_scale_of_a_pdf_gives_its_real_size()
    {
        var file = PdfWith("Ground floor, scale 1:100", "Upper floor M 1 : 50", "No scale, 3 rooms", "Plan 1:100, detail 1:20", "Map 1:100.000");
        var plan = Read(file);
        Assert.Equal((5, true), (plan.Pages, plan.Exact));
        Assert.Equal(29.7, plan.Metres, 0.01);
        Assert.Equal(PlanPage.Most, plan.Picture.Width);
        Assert.True(IsDark(plan, 0.5, 0.5));
        Assert.False(IsDark(plan, 0.45, 0.5));
        Assert.Equal(14.85, Read(file, 2).Metres, 0.01);
        Assert.All([3, 4, 5], page => Assert.Equal((0, false), (Read(file, page).Metres, Read(file, page).Exact)));
    }

    /// A flat of 10 x 8 metres. The door is a block that is used once turned, once mirrored.
    static byte[] DxfWith(int unit, double metre)
    {
        string N(double metres) => (metres * metre).ToString("0.####", CultureInfo.InvariantCulture);
        return Encoding.Latin1.GetBytes(string.Join("\r\n", $"""
            0 SECTION 2 HEADER 9 $INSUNITS 70 {unit} 0 ENDSEC
            0 SECTION 2 BLOCKS 0 BLOCK 8 0 2 Door 70 0 10 {N(1)} 20 {N(1)} 30 0
            0 LINE 8 0 10 {N(1)} 20 {N(1)} 11 {N(1)} 21 {N(1.9)}
            0 ARC 8 0 10 {N(1)} 20 {N(1)} 40 {N(0.9)} 50 0 51 90
            0 ENDBLK 0 ENDSEC
            0 SECTION 2 ENTITIES
            0 LWPOLYLINE 8 Walls 90 4 70 1 10 0 20 0 10 {N(10)} 20 0 10 {N(10)} 20 {N(8)} 10 0 20 {N(8)}
            0 INSERT 2 Door 10 {N(5)} 20 {N(4)} 50 90
            0 INSERT 2 Door 10 {N(5)} 20 {N(4)} 41 -1
            0 TEXT 10 {N(2)} 20 {N(2)} 1 Kitchen
            0 ENDSEC 0 EOF
            """.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData(4, 1000, true)]
    [InlineData(6, 1, true)]
    // Says inches, but nobody lives on 250 metres of them.
    [InlineData(1, 1000, false)]
    [InlineData(0, 100, false)]
    public void The_unit_of_a_dxf_gives_its_real_size(int unit, double metre, bool isExact)
    {
        var plan = Read(DxfWith(unit, metre));
        Assert.Equal(isExact, plan.Exact);
        // 3 hundredths of the longer side as a margin on each side.
        Assert.Equal(10.6, plan.Metres, 0.01);
        double X(double metres) => (metres + 0.3) / 10.6;
        double Y(double metres) => (8.3 - metres) / 8.6;
        Assert.True(IsDark(plan, X(10), Y(3)));
        // The leaf of the turned door, and the middle of the arc of the mirrored one.
        Assert.True(IsDark(plan, X(4.5), Y(4)));
        Assert.True(IsDark(plan, X(5 - 0.9 * Math.Sqrt(0.5)), Y(4 + 0.9 * Math.Sqrt(0.5))));
        Assert.False(IsDark(plan, X(5 + 0.9 * Math.Sqrt(0.5)), Y(4 + 0.9 * Math.Sqrt(0.5))));
    }

    [Fact]
    public void What_is_no_plan_is_refused()
    {
        Assert.Equal("plan_damaged", Assert.Throws<Problem>(() => Read("%PDF-1.4 and nothing else"u8.ToArray())).Reason);
        Assert.Equal("plan_damaged", Assert.Throws<Problem>(() => Read("Dear Sir or Madam,\nthank you"u8.ToArray())).Reason);
        Assert.Equal("plan_empty", Assert.Throws<Problem>(() => Read("0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n"u8.ToArray())).Reason);
        // Each block holds the one before 10 times.
        var bomb = "0 SECTION 2 BLOCKS 0 BLOCK 2 b0 0 LINE 10 0 20 0 11 1 21 1 0 ENDBLK "
            + string.Join(" ", Enumerable.Range(1, 9).Select(i => $"0 BLOCK 2 b{i} " + string.Join(" ", Enumerable.Repeat($"0 INSERT 2 b{i - 1}", 10)) + " 0 ENDBLK"))
            + " 0 ENDSEC 0 SECTION 2 ENTITIES 0 INSERT 2 b9 0 ENDSEC 0 EOF";
        Assert.Equal("plan_large", Assert.Throws<Problem>(() => Read(Encoding.Latin1.GetBytes(bomb.Replace(' ', '\n')))).Reason);
    }
}
