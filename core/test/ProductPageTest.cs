using Vistara.Core;
using Xunit;

public class ProductPageTest
{
    static readonly Uri At = new("https://shop.example.com/chairs/oslo");

    static ProductPage Read(string html) => ProductPage.Read(html, At);

    [Fact]
    public void The_data_for_search_engines_counts_first()
    {
        var page = Read("""
            <html><head><title>Shop</title><meta property="og:image" content="https://cdn.example.com/banner.jpg">
            <script type="application/ld+json">{ "broken": </script>
            <script type="application/ld+json">{"@context":"https://schema.org","@graph":[{"@type":"WebPage","name":"Oslo at the shop"},
              {"@type":["Product"],"name":"Oslo &amp; Bergen  chair","image":["/oslo-1.webp",{"@type":"ImageObject","url":"https://cdn.example.com/oslo-2.jpg"}],
               "width":{"@type":"QuantitativeValue","value":62.5,"unitCode":"CMT"},"height":{"value":"31","unitCode":"INH"},"depth":"58 cm",
               "subjectOf":{"@type":"3DModel","encoding":{"@type":"MediaObject","contentUrl":"https://cdn.example.com/oslo.glb?v=2"}}}]}</script>
            </head><body>Breite: 90 cm</body></html>
            """);
        Assert.Equal("Oslo & Bergen chair", page.Name);
        Assert.Equal("https://cdn.example.com/oslo.glb?v=2", page.Models.Single().ToString());
        Assert.Equal(["https://shop.example.com/oslo-1.webp", "https://cdn.example.com/oslo-2.jpg", "https://cdn.example.com/banner.jpg"], page.Pictures.Select(p => p.ToString()));
        Assert.Equal(0.625, page.Width!.Value, 6);
        Assert.Equal(0.7874, page.Height!.Value, 6);
        Assert.Equal(0.58, page.Depth!.Value, 6);
    }

    [Fact]
    public void Without_them_the_preview_and_the_text_do()
    {
        var page = Read("""
            <title>Regal Malm&ouml; | M&ouml;belhaus</title><meta content='//cdn.example.com/malmo.png?a=1&amp;b=2' property='og:image'>
            <script>var width = "Breite: 5 cm"; load("https:\/\/cdn.example.com\/m\/malmo.glb")</script>
            <table><tr><td>Breite</td><td>80,5 cm</td></tr><tr><th>H&ouml;he (cm)</th><td>202</td></tr><tr><td>Tiefe:</td><td><b>280</b> mm</td></tr></table>
            <h2>Paket</h2>Breite: 90 cm
            """);
        Assert.Equal("Regal Malmö", page.Name);
        Assert.Equal("https://cdn.example.com/m/malmo.glb", page.Models.Single().ToString());
        Assert.Equal("https://cdn.example.com/malmo.png?a=1&b=2", page.Pictures.Single().ToString());
        Assert.Equal((0.805, 2.02, 0.28), (Math.Round(page.Width!.Value, 6), Math.Round(page.Height!.Value, 6), Math.Round(page.Depth!.Value, 6)));
    }

    [Theory]
    [InlineData("B 80 x T 40 x H 75 cm", 0.8, 0.75, 0.4)]
    [InlineData("Maße: 80 x 40 x 75 cm (BxTxH)", 0.8, 0.75, 0.4)]
    [InlineData("Size (W x D x H): 31.5 x 15 x 29 in", 0.8001, 0.7366, 0.381)]
    [InlineData("L: 180cm × B: 90cm × H: 75cm", 1.8, 0.75, 0.9)]
    [InlineData("Length 180 cm, Width 90 cm, Height 75 cm", 1.8, 0.75, 0.9)]
    public void Shops_write_sizes_in_many_ways(string text, double width, double height, double depth)
    {
        var page = Read($"<p>{text}</p>");
        Assert.Equal((width, height, depth), (Math.Round(page.Width!.Value, 4), Math.Round(page.Height!.Value, 4), Math.Round(page.Depth!.Value, 4)));
    }

    [Fact]
    public void What_is_not_there_stays_empty()
    {
        var page = Read("""<title></title><img src="a.jpg">Height 4000 cm. Width 80. <a href="javascript:x.glb">""");
        Assert.Equal(("", 0, 0), (page.Name, page.Models.Count, page.Pictures.Count));
        Assert.Equal((null, null, null), (page.Width, page.Height, page.Depth));
    }
}
