using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Vistara.Core.Sync
{
    public enum DeviceKind { Studio, Headset, Phone }

    /// Has no name: what the user sees is the kind and the day.
    public sealed record PairedDevice
    {
        public string Key { get; init; } = "";
        public DeviceKind Kind { get; init; }
        /// yyyy-MM-dd
        public string Since { get; init; } = "";
    }

    /// The key of this device and the devices it is paired with. Lies in the private folder of the app, never in a project.
    public sealed class Identity
    {
        sealed record Content
        {
            public string Secret { get; init; } = "";
            public IReadOnlyList<PairedDevice> Paired { get; init; } = Array.Empty<PairedDevice>();
        }

        readonly object gate = new object();
        readonly string file;
        Content content;

        Identity(string file, Content content)
        {
            (this.file, this.content) = (file, content);
            Secret = Bytes.FromHex(content.Secret);
            if (Secret.Length != 32)
                throw new FormatException("The key of this device is not valid.");
            Key = Bytes.Hex(Handshake.PublicKey(Secret));
        }

        internal byte[] Secret { get; }

        public string Key { get; }
        public IReadOnlyList<PairedDevice> Paired => content.Paired;

        /// Creates the key on the first start. A damaged file is an error: a new key would silently lose every pairing.
        public static Identity Open(string folder)
        {
            Directory.CreateDirectory(folder);
            OnlyForThisUser(folder);
            var file = Path.Combine(folder, "identity.json");
            if (File.Exists(file))
                return new Identity(file, Json.Read<Content>(File.ReadAllText(file)));
            var identity = new Identity(file, new Content { Secret = Bytes.Hex(Bytes.Random(32)) });
            identity.Save(identity.content);
            return identity;
        }

        public void Remove(string key)
        {
            lock (gate)
                Save(content with { Paired = content.Paired.Where(d => d.Key != key).ToArray() });
        }

        internal void Add(string key, DeviceKind kind)
        {
            var device = new PairedDevice { Key = key, Kind = kind, Since = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
            lock (gate)
                Save(content with { Paired = content.Paired.Where(d => d.Key != key).Append(device).ToArray() });
        }

        internal bool Knows(string key) => content.Paired.Any(d => d.Key == key);

        void Save(Content changed)
        {
            ProjectFolder.Replace(file, Json.Write(changed), null);
            content = changed;
        }

        // Windows keeps the profile of a user to that user. Elsewhere others may read a new folder.
        static void OnlyForThisUser(string folder)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && chmod(folder, 0x1C0) != 0) // 0700
                throw new IOException("The folder for the key cannot be protected.");
        }

        [DllImport("libc", SetLastError = true)]
        static extern int chmod(string path, uint mode);
    }
}
