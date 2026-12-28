using System;
using System.IO;
using System.Linq;

namespace Vistara.Core.Sync
{
    /// What the Studio answers in one byte before anything is encrypted. Only a hint for the user: anyone could have sent it.
    public enum Refusal { None = 0, Version = 1, PairingClosed = 2, Busy = 3 }

    public sealed class RefusedException : IOException
    {
        internal RefusedException(Refusal reason) : base("The other side refused the connection.") => Reason = reason;
        public Refusal Reason { get; }
    }

    /// The Studio that answered is not paired with this device. It has not learned who asked.
    sealed class StrangerException : IOException
    {
        public StrangerException() : base("The other side is not paired.") { }
    }

    /// 2 bytes of length, big endian, then the content. After the handshake the content is encrypted.
    sealed class Frames : IDisposable
    {
        public const int MostPlain = ushort.MaxValue - Cipher.Tag;
        public const byte Version = 1;

        static readonly byte[] Magic = Bytes.Ascii("vistara");

        readonly Stream stream;
        readonly byte[] outgoing = new byte[2 + ushort.MaxValue];
        readonly byte[] incoming = new byte[ushort.MaxValue];
        readonly byte[] plain = new byte[ushort.MaxValue];
        Cipher? send;
        Cipher? receive;

        public Frames(Stream stream) => this.stream = stream;

        public byte[] Hash { get; private set; } = Array.Empty<byte>();
        /// The key of the other side in hexadecimal.
        public string Remote { get; private set; } = "";
        public bool Pairs { get; private set; }

        public void Secure(Cipher send, Cipher receive) => (this.send, this.receive) = (send, receive);

        /// 7 bytes "vistara", the version, then p to pair or s for a session.
        public static byte[] Prologue(bool pairs) => Magic.Concat(new[] { Version, (byte)(pairs ? 'p' : 's') }).ToArray();

        /// The side of the device that connects.
        public static Frames Connect(Stream stream, Identity me, bool pairs)
        {
            var frames = new Frames(stream) { Pairs = pairs };
            var prologue = Prologue(pairs);
            stream.Write(prologue, 0, prologue.Length);
            var handshake = new Handshake(true, prologue, me.Secret);
            frames.Write(handshake.Write());
            var answer = frames.Read();
            if (answer.Length == 1)
                throw new RefusedException((Refusal)answer[0]);
            handshake.Read(answer);
            if (!pairs && !me.Knows(Bytes.Hex(handshake.Remote)))
                throw new StrangerException();
            frames.Write(handshake.Write());
            frames.Finish(handshake);
            return frames;
        }

        /// The side of the Studio. The caller still has to check Remote.
        public static Frames Accept(Stream stream, Identity me, Func<bool, Refusal> refuse)
        {
            var frames = new Frames(stream);
            var prologue = new byte[Magic.Length + 2];
            frames.Fill(prologue, prologue.Length);
            var mode = prologue[Magic.Length + 1];
            if (!prologue.Take(Magic.Length).SequenceEqual(Magic) || (mode != 'p' && mode != 's'))
                throw new ProtocolException("Not a Vistara connection.");
            frames.Pairs = mode == 'p';
            var refusal = prologue[Magic.Length] != Version ? Refusal.Version : refuse(frames.Pairs);
            if (refusal != Refusal.None)
            {
                frames.Write(new[] { (byte)refusal });
                throw new RefusedException(refusal);
            }
            var handshake = new Handshake(false, prologue, me.Secret);
            handshake.Read(frames.Read());
            frames.Write(handshake.Write());
            handshake.Read(frames.Read());
            frames.Finish(handshake);
            return frames;
        }

        void Finish(Handshake handshake)
        {
            var (s, r) = handshake.Split();
            Secure(s, r);
            Hash = handshake.Hash;
            Remote = Bytes.Hex(handshake.Remote);
        }

        public void Write(byte[] content) => Write(content, 0, content.Length);

        public void Write(byte[] content, int at, int count)
        {
            if (send != null)
                count = send.Encrypt(null, content, at, count, outgoing, 2);
            else
                Buffer.BlockCopy(content, at, outgoing, 2, count);
            outgoing[0] = (byte)(count >> 8);
            outgoing[1] = (byte)count;
            stream.Write(outgoing, 0, 2 + count);
        }

        public byte[] Read() => ReadShared().ToArray();

        /// Valid until the next read.
        public ArraySegment<byte> ReadShared()
        {
            Fill(incoming, 2);
            var count = incoming[0] << 8 | incoming[1];
            if (count == 0 || (receive != null && count <= Cipher.Tag))
                throw new ProtocolException("An empty frame.");
            Fill(incoming, count);
            if (receive == null)
                return new ArraySegment<byte>(incoming, 0, count);
            return new ArraySegment<byte>(plain, 0, receive.Decrypt(null, incoming, 0, count, plain, 0));
        }

        void Fill(byte[] buffer, int count)
        {
            for (var at = 0; at < count;)
            {
                var read = stream.Read(buffer, at, count - at);
                if (read <= 0)
                    throw new EndOfStreamException();
                at += read;
            }
        }

        public void Dispose() => stream.Dispose();
    }
}
