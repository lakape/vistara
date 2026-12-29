using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Vistara.Core.Sync
{
    // docs/sync.md describes every message. The number of a message is its place in Wire.Kinds.

    /// The Studio says which project is open. Log is new with every start of the Studio.
    sealed record Open
    {
        public string Project { get; init; } = "";
        public string Log { get; init; } = "";
    }

    /// The device says what it has. Seq is -1 if it needs everything.
    sealed record Join
    {
        public string Log { get; init; } = "";
        public long Seq { get; init; } = -1;
    }

    sealed record Welcome
    {
        /// The number of this device in the log. The Studio is 0.
        public int You { get; init; }
        /// The state that Project shows, or that the device has already.
        public long Seq { get; init; }
        public long Saved { get; init; }
        /// The last edit of this device that is part of the log.
        public string? Last { get; init; }
        public Project? Project { get; init; }
    }

    /// An edit as it became part of the project. Before is what was really there.
    sealed record Edited
    {
        public long Seq { get; init; }
        public int By { get; init; }
        /// It replaced a version its maker had not seen.
        public bool Over { get; init; }
        public Edit Edit { get; init; } = new Edit();
    }

    enum RefusedFor { Held, Invalid }

    sealed record Refused
    {
        public string Id { get; init; } = "";
        public RefusedFor Reason { get; init; }
    }

    /// Everything up to Seq is on the disk of the Studio.
    sealed record Saved
    {
        public long Seq { get; init; }
    }

    sealed record Hold
    {
        public string Part { get; init; } = "";
    }

    sealed record Release
    {
        public string Part { get; init; } = "";
    }

    /// All held parts and who holds them.
    sealed record Held
    {
        /// Not an interface: apps that are compiled ahead have nothing to fill it with, and the connection would end here.
        public Dictionary<string, int> Parts { get; init; } = new Dictionary<string, int>();
    }

    /// Where a held piece is right now. May get lost, and is no part of the project.
    public sealed record Drag
    {
        public string Part { get; init; } = "";
        /// Set by the Studio.
        public int By { get; init; }
        public Vec3 Position { get; init; }
        public Rotation Rotation { get; init; } = Rotation.None;
        public Vec3? Size { get; init; }

        internal bool IsValid => IsFinite(Position) && (Size == null || IsFinite(Size.Value))
            && Math.Abs(Rotation.X * Rotation.X + Rotation.Y * Rotation.Y + Rotation.Z * Rotation.Z + Rotation.W * Rotation.W - 1) < 0.001;

        static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    }

    sealed record Ping
    {
    }

    /// The device has a scan for the Studio.
    sealed record ScanOffer
    {
        public string Id { get; init; } = "";
        public IReadOnlyList<ScanFile> Files { get; init; } = Array.Empty<ScanFile>();
    }

    sealed record ScanFile
    {
        public string Name { get; init; } = "";
        public long Size { get; init; }
        /// SHA-256 in hexadecimal.
        public string Hash { get; init; } = "";
    }

    sealed record ScanResult
    {
        public string Id { get; init; } = "";
        public bool Ok { get; init; }
        /// Null if the scan has arrived, or the Studio just does not want more of them.
        public ScanProblem? Reason { get; init; }
    }

    /// The Studio cannot write to its disk. The scan goes on by itself as soon as it can.
    sealed record ScanWaits
    {
        public string Id { get; init; } = "";
    }

    /// Unfit: too large, or with files that do not belong to a scan. Taken: another scan with this id is there. Damaged: its files do not fit together. Newer: from an app that is newer than the Studio.
    enum ScanProblem { Unfit, Taken, Damaged, Newer }

    /// Asks for a piece of an asset, or of a file of an offered scan.
    sealed record Get
    {
        public string? Scan { get; init; }
        public string Name { get; init; } = "";
        public long From { get; init; }
        public int Count { get; init; }
    }

    /// The answer to the oldest open Get. Binary.
    sealed record Data
    {
        public long From { get; init; }
        /// Of the whole file.
        public long Size { get; init; }
        public byte[] Content { get; init; } = Array.Empty<byte>();
    }

    /// The other answer: there is no such file here.
    sealed record Missing
    {
    }

    /// The Studio ends the connection because this device is not paired any more.
    sealed record Unpaired
    {
    }

    /// 1 byte with the kind of message, then JSON, except for Data.
    static class Wire
    {
        // The place is the number of the kind.
        static readonly (Type Type, Func<string, object> Read)[] Kinds =
        {
            (typeof(void), _ => throw new FormatException()),
            Kind<Open>(), Kind<Join>(), Kind<Welcome>(), Kind<Edit>(), Kind<Edited>(), Kind<Refused>(), Kind<Saved>(), Kind<Hold>(), Kind<Release>(),
            Kind<Held>(), Kind<Drag>(), Kind<Ping>(), Kind<ScanOffer>(), Kind<ScanResult>(), Kind<Get>(), Kind<Data>(), Kind<Missing>(), Kind<Unpaired>(), Kind<ScanWaits>(),
        };

        static (Type, Func<string, object>) Kind<T>() where T : class => (typeof(T), json => Json.Read<T>(json));

        /// As JSON. Refuses text that is not valid Unicode, before it gets into a project and cannot be sent.
        public static int SizeOf(object value)
        {
            try
            {
                return Utf8.GetByteCount(Json.Write(value));
            }
            catch (EncoderFallbackException e)
            {
                throw new FormatException("A text is not valid.", e);
            }
        }

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static byte[] Encode(object message)
        {
            var kind = (byte)Array.FindIndex(Kinds, k => k.Type == message.GetType());
            if (message is Data data)
            {
                var bytes = new byte[17 + data.Content.Length];
                bytes[0] = kind;
                BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(1), data.From);
                BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(9), data.Size);
                Buffer.BlockCopy(data.Content, 0, bytes, 17, data.Content.Length);
                return bytes;
            }
            var json = Json.Write(message);
            var text = new byte[1 + Utf8.GetByteCount(json)];
            text[0] = kind;
            Utf8.GetBytes(json, 0, json.Length, text, 1);
            return text;
        }

        public static object Decode(byte[] bytes)
        {
            if (bytes.Length == 0 || bytes[0] >= Kinds.Length)
                throw new ProtocolException("An unknown message.");
            var kind = Kinds[bytes[0]];
            if (kind.Type == typeof(Data))
            {
                if (bytes.Length < 17)
                    throw new ProtocolException("A message is too short.");
                return new Data
                {
                    From = BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(1)),
                    Size = BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(9)),
                    Content = bytes.AsSpan(17).ToArray(),
                };
            }
            try
            {
                return kind.Read(Utf8.GetString(bytes, 1, bytes.Length - 1));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                throw new ProtocolException("A message is malformed.");
            }
        }
    }
}
