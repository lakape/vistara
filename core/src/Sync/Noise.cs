using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;

[assembly: InternalsVisibleTo("Vistara.Core.Test")]
[assembly: InternalsVisibleTo("Vistara.App.Tests")]
[assembly: InternalsVisibleTo("vistara-photos")]

namespace Vistara.Core.Sync
{
    /// The other side broke the protocol. The connection ends. Never says what was received.
    sealed class ProtocolException : IOException
    {
        public ProtocolException(string problem) : base(problem) { }
    }

    static class Bytes
    {
        public static byte[] Random(int count)
        {
            var bytes = new byte[count];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(bytes);
            return bytes;
        }

        public static byte[] Hash(params byte[][] parts)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(parts.SelectMany(p => p).ToArray());
        }

        public static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

        public static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        public static byte[] FromHex(string hex)
        {
            if (hex.Length % 2 != 0)
                throw new FormatException("Not a hexadecimal number.");
            return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(2 * i, 2), 16)).ToArray();
        }
    }

    /// One direction of an encrypted connection: ChaCha20-Poly1305 with a counter as nonce.
    /// A frame that is changed, repeated, left out or out of order does not decrypt.
    sealed class Cipher
    {
        public const int Tag = 16;

        readonly KeyParameter key;
        readonly byte[] nonce = new byte[12];
        ulong count;

        public Cipher(byte[] key) => this.key = new KeyParameter(key);

        public int Encrypt(byte[]? extra, byte[] from, int at, int length, byte[] to, int toAt) => Run(true, extra, from, at, length, to, toAt);

        public int Decrypt(byte[]? extra, byte[] from, int at, int length, byte[] to, int toAt) => Run(false, extra, from, at, length, to, toAt);

        int Run(bool encrypt, byte[]? extra, byte[] from, int at, int length, byte[] to, int toAt)
        {
            if (count == ulong.MaxValue)
                throw new ProtocolException("The key is used up.");
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), count);
            try
            {
                var aead = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
                aead.Init(encrypt, new AeadParameters(key, 8 * Tag, nonce, extra ?? Array.Empty<byte>()));
                var written = aead.ProcessBytes(from, at, length, to, toAt);
                written += aead.DoFinal(to, toAt + written);
                count++;
                return written;
            }
            catch (CryptoException)
            {
                throw new ProtocolException("A frame does not decrypt.");
            }
        }
    }

    /// Noise_XX_25519_ChaChaPoly_SHA256 (noiseprotocol.org): both sides prove their key, and a recording stays secret
    /// even if a key is stolen later. The device that connects writes, reads, writes. The Studio reads, writes, reads.
    sealed class Handshake
    {
        const int Key = 32;
        const int Sealed = Key + Cipher.Tag;

        readonly byte[] self;
        readonly byte[] ephemeral;
        readonly bool connects;
        byte[] remoteEphemeral = Array.Empty<byte>();
        byte[] chain;
        Cipher? cipher;
        int step;

        /// The ephemeral key is only given in tests.
        public Handshake(bool connects, byte[] prologue, byte[] self, byte[]? ephemeral = null)
        {
            this.connects = connects;
            this.self = self;
            this.ephemeral = ephemeral ?? Bytes.Random(Key);
            chain = Bytes.Ascii("Noise_XX_25519_ChaChaPoly_SHA256");
            Hash = Bytes.Hash(chain, prologue);
        }

        /// Covers everything both sides have seen, so it differs as soon as someone in the middle changes anything.
        public byte[] Hash { get; private set; }

        public byte[] Remote { get; private set; } = Array.Empty<byte>();

        public static byte[] PublicKey(byte[] secret) => new X25519PrivateKeyParameters(secret).GeneratePublicKey().GetEncoded();

        public byte[] Write(byte[]? payload = null)
        {
            Expect(connects ? step == 0 || step == 2 : step == 1);
            var message = Array.Empty<byte>();
            if (step < 2)
            {
                message = PublicKey(ephemeral);
                MixHash(message);
            }
            if (step == 1)
            {
                Mix(ephemeral, remoteEphemeral);
                message = Join(message, Seal(PublicKey(self)));
                Mix(self, remoteEphemeral);
            }
            if (step == 2)
            {
                message = Join(message, Seal(PublicKey(self)));
                Mix(self, remoteEphemeral);
            }
            step++;
            return Join(message, Seal(payload ?? Array.Empty<byte>()));
        }

        /// Returns the payload.
        public byte[] Read(byte[] message)
        {
            Expect(connects ? step == 1 : step == 0 || step == 2);
            var at = 0;
            if (step < 2)
            {
                remoteEphemeral = Next(Key);
                MixHash(remoteEphemeral);
            }
            if (step == 1)
            {
                Mix(ephemeral, remoteEphemeral);
                Remote = Open(Next(Sealed));
                Mix(ephemeral, Remote);
            }
            if (step == 2)
            {
                Remote = Open(Next(Sealed));
                Mix(ephemeral, Remote);
            }
            step++;
            return Open(Next(message.Length - at));

            byte[] Next(int count)
            {
                if (count < 0 || message.Length - at < count)
                    throw new ProtocolException("A handshake message is too short.");
                at += count;
                return message.AsSpan(at - count, count).ToArray();
            }
        }

        public (Cipher Send, Cipher Receive) Split()
        {
            Expect(step == 3);
            var (first, second) = Derive(chain, Array.Empty<byte>());
            return connects ? (new Cipher(first), new Cipher(second)) : (new Cipher(second), new Cipher(first));
        }

        static void Expect(bool holds)
        {
            if (!holds)
                throw new InvalidOperationException("Not the turn of this side.");
        }

        void Mix(byte[] secret, byte[] theirs)
        {
            var shared = new byte[Key];
            try
            {
                new X25519PrivateKeyParameters(secret).GenerateSecret(new X25519PublicKeyParameters(theirs), shared, 0);
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                throw new ProtocolException("A key is not valid.");
            }
            byte[] key;
            (chain, key) = Derive(chain, shared);
            cipher = new Cipher(key);
        }

        void MixHash(byte[] data) => Hash = Bytes.Hash(Hash, data);

        byte[] Seal(byte[] plain)
        {
            var text = plain;
            if (cipher != null)
            {
                text = new byte[plain.Length + Cipher.Tag];
                cipher.Encrypt(Hash, plain, 0, plain.Length, text, 0);
            }
            MixHash(text);
            return text;
        }

        byte[] Open(byte[] text)
        {
            var plain = text;
            if (cipher != null)
            {
                if (text.Length < Cipher.Tag)
                    throw new ProtocolException("A handshake message is too short.");
                plain = new byte[text.Length - Cipher.Tag];
                cipher.Decrypt(Hash, text, 0, text.Length, plain, 0);
            }
            MixHash(text);
            return plain;
        }

        static byte[] Join(byte[] a, byte[] b) => a.Concat(b).ToArray();

        /// HKDF-SHA256 with the chain as salt, no info and 2 outputs.
        static (byte[], byte[]) Derive(byte[] salt, byte[] input)
        {
            using var extract = new HMACSHA256(salt);
            using var expand = new HMACSHA256(extract.ComputeHash(input));
            var first = expand.ComputeHash(new byte[] { 1 });
            return (first, expand.ComputeHash(Join(first, new byte[] { 2 })));
        }
    }
}
