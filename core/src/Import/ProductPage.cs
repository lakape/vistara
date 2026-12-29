using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Vistara.Core
{
    /// What the page of a shop says about a piece. Pages are made for people, so anything can be missing. Sizes are metres.
    public sealed class ProductPage
    {
        public string Name { get; private set; } = "";
        /// Files in glTF, the best first.
        public IReadOnlyList<Uri> Models { get; private set; } = Array.Empty<Uri>();
        public IReadOnlyList<Uri> Pictures { get; private set; } = Array.Empty<Uri>();
        public double? Width { get; private set; }
        public double? Height { get; private set; }
        public double? Depth { get; private set; }

        const string Number = @"(\d+(?:[.,]\d+)?)", Unit = @"(cm|mm|m|inch|in|""|″)?", Letter = "([BWTDLH])", By = @"\s*[x×*/]\s*";
        /// The words of the shops, one line for each of width, height, depth and length.
        static readonly string[] Words = { "Breite|Width|Gesamtbreite|Overall width", "Höhe|Height|Gesamthöhe|Overall height", "Tiefe|Depth|Gesamttiefe|Overall depth", "Länge|Length|Gesamtlänge|Overall length" };

        public static ProductPage Read(string html, Uri page)
        {
            var found = new ProductPage();
            var (models, pictures, size) = (new List<string>(), new List<string>(), new double?[4]);
            foreach (var product in Data(html).OrderByDescending(p => Texts(p["image"]).Any()))
            {
                if (found.Name == "")
                    found.Name = Clean((string?)(product["name"] as JValue) ?? "");
                pictures.AddRange(Texts(product["image"]));
                models.AddRange(product.Descendants().OfType<JProperty>().Where(p => p.Name == "contentUrl").SelectMany(p => Texts(p.Value)).Where(IsModel));
                Take(size, 0, Measure(product["width"]));
                Take(size, 1, Measure(product["height"]));
                Take(size, 2, Measure(product["depth"]));
                foreach (var more in (product["additionalProperty"] as JToken)?.SelectTokens("$..*").OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    for (var i = 0; i < 4; i++)
                        if (Matches((string?)(more["name"] as JValue) ?? "", $@"^\s*(?:{Words[i]})\b").Any())
                            Take(size, i, Measure(more));
            }
            var metas = Matches(html, @"<meta\b[^>]*>").Select(m => m.Value).ToArray();
            string? Meta(string name) => metas.Where(m => string.Equals(Attribute(m, "property") ?? Attribute(m, "name"), name, StringComparison.OrdinalIgnoreCase)).Select(m => Attribute(m, "content")).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
            pictures.AddRange(new[] { Meta("og:image:secure_url"), Meta("og:image"), Meta("twitter:image") }.OfType<string>());
            if (found.Name == "")
                found.Name = Clean((Meta("og:title") ?? Matches(html, @"<title\b[^>]*>([^<]*)").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).FirstOrDefault() ?? "").Split('|')[0]);
            // Also those inside of scripts, where slashes are often written as \/.
            var plain = html.Replace("\\/", "/").Replace("\\u002F", "/").Replace("\\u002f", "/");
            models.AddRange(Matches(plain, @"[^\s""'<>()\\=]+\.glb(?:\?[^\s""'<>()\\]*)?").Select(m => WebUtility.HtmlDecode(m.Value)));

            var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"(?is)<(script|style)\b.*?</\1\s*>", " "), "<[^>]*>", " "));
            Together(text, size);
            for (var i = 0; i < 4; i++)
                foreach (var m in Matches(text, $@"\b(?:{Words[i]})\b\s*(?:[(\[]\s*{Unit}\s*[)\]])?\s*[:=]?\s*{Number}\s*{Unit}(?!\w)"))
                    // Without a unit it may be anything.
                    if ((m.Groups[3].Success ? m.Groups[3] : m.Groups[1]) is { Success: true } unit)
                        Take(size, i, Metres(m.Groups[2].Value, unit.Value));

            // The length of a table is what stands along the wall, its width goes into the room.
            if (size[3] != null && size[2] == null)
                (size[0], size[2]) = (size[3], size[0]);
            (found.Width, found.Height, found.Depth) = (size[0] ?? size[3], size[1], size[2]);
            (found.Models, found.Pictures) = (Links(models, page), Links(pictures, page));
            return found;
        }

        /// "B 80 x T 40 x H 75 cm", "80 x 40 x 75 cm (BxTxH)" and "BxTxH: 80 x 40 x 75 cm".
        static void Together(string text, double?[] size)
        {
            var letters = Letter + By + Letter + By + Letter;
            var numbers = Number + @"\s*" + Unit + By + Number + @"\s*" + Unit + By + Number + @"\s*" + Unit;
            var one = Letter + @"\s*[:.]?\s*" + Number + @"\s*" + Unit;
            // Where the letters are, and where numbers and units.
            foreach (var (pattern, letter, number) in new[]
            {
                ($@"(?<!\w){one}{By}{one}{By}{one}(?!\w)", new[] { 1, 4, 7 }, new[] { 2, 5, 8 }),
                ($@"(?<!\w){letters}\s*\)?\s*[:=]?\s*{numbers}(?!\w)", new[] { 1, 2, 3 }, new[] { 4, 6, 8 }),
                ($@"(?<!\w){numbers}\s*\(?\s*{letters}(?!\w)", new[] { 7, 8, 9 }, new[] { 1, 3, 5 }),
            })
                foreach (var m in Matches(text, pattern))
                {
                    // One unit at the end counts for all.
                    var last = m.Groups[number[2] + 1];
                    if (!last.Success)
                        continue;
                    for (var i = 0; i < 3; i++)
                        Take(size, "BWHTDL".IndexOf(char.ToUpperInvariant(m.Groups[letter[i]].Value[0])) switch { 0 or 1 => 0, 2 => 1, 3 or 4 => 2, _ => 3 },
                            Metres(m.Groups[number[i]].Value, m.Groups[number[i] + 1] is { Success: true } own ? own.Value : last.Value));
                }
        }

        static bool IsModel(string link) => link.Split('?')[0].EndsWith(".glb", StringComparison.OrdinalIgnoreCase);

        /// The first one counts. The next ones are often those of the parcel.
        static void Take(double?[] size, int axis, double? metres)
        {
            if (size[axis] == null && metres is { } m && m >= 0.01 && m <= 20)
                size[axis] = m;
        }

        static double? Metres(string number, string unit) =>
            double.TryParse(number.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                ? n * unit.ToLowerInvariant() switch { "mm" => 0.001, "m" => 1, "in" or "inch" or "\"" or "″" => 0.0254, _ => 0.01 } : (double?)null;

        /// A number with a code of UN/CEFACT for its unit, or a text.
        static double? Measure(JToken? token)
        {
            if (token is JArray { Count: > 0 } all)
                token = all[0];
            if (token is JValue { Value: { } } value)
                return Matches(value.ToString(CultureInfo.InvariantCulture), $@"^\s*{Number}\s*{Unit}\s*$").Select(m => Metres(m.Groups[1].Value, m.Groups[2].Value)).FirstOrDefault();
            if (!(token is JObject o) || !(o["value"] is JValue { Value: { } } number))
                return null;
            var unit = (((string?)(o["unitCode"] as JValue)) ?? (string?)(o["unitText"] as JValue) ?? "").Trim().ToUpperInvariant();
            var text = number.ToString(CultureInfo.InvariantCulture);
            return unit switch
            {
                "" => Measure(number),
                "CMT" or "CM" => Metres(text, "cm"),
                "MMT" or "MM" => Metres(text, "mm"),
                "MTR" or "M" => Metres(text, "m"),
                "INH" or "IN" => Metres(text, "in"),
                "FOT" or "FT" => Metres(text, "m") * 0.3048,
                _ => null,
            };
        }

        /// The products in the data for search engines, https://schema.org/Product.
        static IEnumerable<JObject> Data(string html)
        {
            foreach (var script in Matches(html, @"<script\b[^>]*application/ld\+json[^>]*>(.*?)</script\s*>"))
            {
                JToken data;
                try
                {
                    data = JToken.Parse(script.Groups[1].Value);
                }
                catch (JsonException)
                {
                    continue;
                }
                foreach (var o in (data is JContainer all ? all.DescendantsAndSelf() : Enumerable.Empty<JToken>()).OfType<JObject>())
                    if (Texts(o["@type"]).Any(t => t == "Product" || t == "ProductGroup" || t == "ProductModel" || t == "3DModel"))
                        yield return o;
            }
        }

        static IEnumerable<string> Texts(JToken? token) => token switch
        {
            JValue { Value: string text } => new[] { text },
            JArray all => all.SelectMany(Texts),
            JObject o => Texts(o["contentUrl"] ?? o["url"]),
            _ => Enumerable.Empty<string>(),
        };

        static IReadOnlyList<Uri> Links(IEnumerable<string> links, Uri page) =>
            links.Select(l => Uri.TryCreate(page, l.Trim(), out var uri) && (uri.Scheme == "https" || uri.Scheme == "http") ? uri : null).OfType<Uri>().Distinct().ToArray();

        static string? Attribute(string tag, string name) =>
            Matches(tag, $@"\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)')").Select(m => WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)).FirstOrDefault();

        static string Clean(string name)
        {
            var text = Regex.Replace(WebUtility.HtmlDecode(name), @"\s+", " ").Trim();
            return text.Length <= 80 ? text : text.Substring(0, 80).TrimEnd() + "…";
        }

        /// A page that is made to stop the search only ends it.
        static IReadOnlyList<Match> Matches(string text, string pattern)
        {
            var found = new List<Match>();
            try
            {
                for (var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); m.Success && found.Count < 1000; m = m.NextMatch())
                    found.Add(m);
            }
            catch (RegexMatchTimeoutException)
            {
            }
            return found;
        }
    }
}
