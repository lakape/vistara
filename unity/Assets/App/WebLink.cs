using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Vistara.Core;

namespace Vistara.App
{
    /// Loads a piece from a link: a 3D file, a picture, or the page of a shop with either. Only when the user gives one, and like a browser
    /// without a history: no cookies, and nothing about the home.
    public static class WebLink
    {
        public sealed class Found
        {
            public string File = "";
            public bool IsModel;
            public string Name = "";
            /// Width, height and depth in metres, where the page says them.
            public double?[] Size = new double?[3];
        }

        const int MostPage = 16 << 20, MostPicture = 64 << 20, MostModel = 256 << 20;

        static readonly HttpClient client = Client();

        static HttpClient Client()
        {
            var client = new HttpClient(new HttpClientHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, MaxAutomaticRedirections = 8 })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            // Shops show less to what does not call itself a browser.
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,model/gltf-binary,image/webp,image/png,image/jpeg,*/*;q=0.5");
            return client;
        }

        /// People copy links with and without the start.
        public static Uri? Read(string text)
        {
            text = text.Trim();
            if (text.Length == 0 || text.Any(char.IsWhiteSpace))
                return null;
            if (!text.Contains("://"))
                text = "https://" + text;
            return Uri.TryCreate(text, UriKind.Absolute, out var link) && (link.Scheme == "https" || link.Scheme == "http") && link.Host.Contains('.') ? link : null;
        }

        /// The first link in what another app shares, which often has the name of the page before it.
        public static Uri? Find(string text) =>
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(t => t.StartsWith("http", StringComparison.OrdinalIgnoreCase)).Select(Read).FirstOrDefault(l => l != null);

        /// Null if the page shows no piece. The file lies in this folder, which is emptied first.
        public static async Task<Found?> Load(Uri link, string folder, Action<float> progress, CancellationToken cancel)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);

            var (bytes, from, charset) = await Get(link, MostModel, progress, cancel);
            if (Kept(bytes, folder) is { } itself)
            {
                itself.Name = Workbench.NameOf(Uri.UnescapeDataString(from.AbsolutePath));
                return itself;
            }
            if (bytes.Length > MostPage)
                return null;
            var text = charset.GetString(bytes);
            var page = await Task.Run(() => ProductPage.Read(text, from), cancel);
            // A page can name what is not there any more.
            foreach (var (part, most) in page.Models.Take(3).Select(m => (m, MostModel)).Concat(page.Pictures.Take(4).Select(p => (p, MostPicture))))
                try
                {
                    var (file, _, _) = await Get(part, most, progress, cancel);
                    if (!(Kept(file, folder) is { } found))
                        continue;
                    (found.Name, found.Size) = (page.Name, new[] { page.Width, page.Height, page.Depth });
                    return found;
                }
                catch (HttpRequestException)
                {
                }
            return null;
        }

        static async Task<(byte[] Bytes, Uri From, Encoding Charset)> Get(Uri link, int most, Action<float> progress, CancellationToken cancel)
        {
            progress(-1);
            using var answer = await client.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, cancel);
            answer.EnsureSuccessStatusCode();
            var length = answer.Content.Headers.ContentLength;
            if (length > most)
                throw new HttpRequestException("Too big.");
            using var from = await answer.Content.ReadAsStreamAsync();
            using var to = new MemoryStream();
            var part = new byte[1 << 16];
            for (int read; (read = await from.ReadAsync(part, 0, part.Length, cancel)) > 0;)
            {
                to.Write(part, 0, read);
                if (to.Length > most)
                    throw new HttpRequestException("Too big.");
                if (length > 1 << 20)
                    progress((float)to.Length / length.Value);
            }
            var charset = Encoding.UTF8;
            try
            {
                if (answer.Content.Headers.ContentType?.CharSet is { } name)
                    charset = Encoding.GetEncoding(name.Trim('"'));
            }
            catch (ArgumentException)
            {
            }
            return (to.ToArray(), answer.RequestMessage.RequestUri, charset);
        }

        /// A file whose length is known, too large for the memory. What is there already is not loaded again.
        public static async Task Save(Uri link, string file, long length, Action<long> progress, CancellationToken cancel)
        {
            var before = new FileInfo(file) is { Exists: true } there && there.Length < length ? there.Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, link);
            if (before > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(before, null);
            using var answer = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            answer.EnsureSuccessStatusCode();
            using var from = await answer.Content.ReadAsStreamAsync();
            // A server that cannot go on from there sends all of it.
            using var to = new FileStream(file, before > 0 && answer.StatusCode == System.Net.HttpStatusCode.PartialContent ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var part = new byte[1 << 18];
            for (int read; (read = await from.ReadAsync(part, 0, part.Length, cancel)) > 0;)
            {
                await to.WriteAsync(part, 0, read, cancel);
                if (to.Length > length)
                    break;
                progress(to.Length);
            }
            if (to.Length != length)
                throw new IOException("Not the file that was asked for.");
        }

        /// What a file is says its start, not the server.
        static Found? Kept(byte[] bytes, string folder)
        {
            bool Starts(params byte[] with) => bytes.Length > 12 && with.Select((b, i) => bytes[i] == b).All(b => b);
            var ending = Starts((byte)'g', (byte)'l', (byte)'T', (byte)'F') ? ".glb" : Starts(0x89, (byte)'P', (byte)'N', (byte)'G') ? ".png" : Starts(0xFF, 0xD8, 0xFF) ? ".jpg" : ModelFile.IsWebP(bytes) ? ".webp" : null;
            if (ending == null)
                return null;
            var file = Path.Combine(folder, "piece" + ending);
            File.WriteAllBytes(file, bytes);
            return new Found { File = file, IsModel = ending == ".glb" };
        }
    }
}
