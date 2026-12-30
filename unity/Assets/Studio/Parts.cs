using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Vistara.App;

namespace Vistara.Studio
{
    /// Files of others that the Studio loads once, after the user has agreed. Each is one fixed state, checked by its hash,
    /// so nobody can put something else in its place.
    public sealed class Parts
    {
        public readonly struct Part
        {
            public readonly string Name, From, Hash;
            public readonly long Length;
            public Part(string name, string from, long length, string hash) => (Name, From, Length, Hash) = (name, from, length, hash);
        }

        readonly string folder;
        readonly Part[] parts;

        public Parts(string folder, params Part[] parts) => (this.folder, this.parts) = (folder, parts);

        public bool AreThere => parts.All(IsThere);
        bool IsThere(Part part) => new FileInfo(Path.Combine(folder, part.Name)) is { Exists: true } file && file.Length == part.Length;

        public long Length => parts.Sum(p => p.Length);

        /// Throws if a part does not arrive as it should be. The parts that did stay.
        public async Task Load(Action<float> progress, CancellationToken cancel)
        {
            Directory.CreateDirectory(folder);
            var (all, before) = ((float)Length, 0L);
            foreach (var part in parts)
            {
                var (file, start) = (Path.Combine(folder, part.Name), before);
                before += part.Length;
                if (IsThere(part))
                    continue;
                var half = file + ".part";
                await WebLink.Save(new Uri(part.From), half, part.Length, done => progress((start + done) / all), cancel);
                var found = await Task.Run(() =>
                {
                    using var from = File.OpenRead(half);
                    using var sha = SHA256.Create();
                    return BitConverter.ToString(sha.ComputeHash(from)).Replace("-", "").ToLowerInvariant();
                });
                if (found != part.Hash)
                {
                    File.Delete(half);
                    throw new IOException("Not the file that was asked for.");
                }
                File.Delete(file);
                File.Move(half, file);
            }
        }
    }
}