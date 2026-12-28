using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;

namespace Vistara.Core.Sync
{
    public enum PairingState
    {
        /// The user has not answered on this device yet.
        Comparing,
        /// Waits for the answer on the other device.
        Waiting,
        Paired,
        Failed,
    }

    /// Both devices show the same 6 digits, and the user says on both that they match.
    /// The Studio commits to its number before it sees the number of the device. Someone in the middle has to commit to one
    /// on each side before knowing the rest, so there is a single guess with a chance of 1 in 1,000,000.
    public sealed class Pairing : IDisposable
    {
        internal const int Seconds = 120;
        const int Number = 32;

        readonly object gate = new object();
        readonly Frames frames;
        readonly Identity me;
        readonly DeviceKind kind;
        DeviceKind? theirs;
        bool mine;

        internal Pairing(Frames frames, Identity me, DeviceKind kind)
        {
            (this.frames, this.me, this.kind) = (frames, me, kind);
            var number = Bytes.Random(Number);
            if (kind == DeviceKind.Studio)
            {
                frames.Write(Commitment(frames.Hash, number));
                var device = ReadNumber();
                frames.Write(number);
                Code = CodeOf(frames.Hash, device, number);
            }
            else
            {
                var commitment = ReadNumber();
                frames.Write(number);
                var studio = ReadNumber();
                if (!Commitment(frames.Hash, studio).SequenceEqual(commitment))
                    throw new ProtocolException("The number is not the promised one.");
                Code = CodeOf(frames.Hash, number, studio);
            }
        }

        /// 6 digits.
        public string Code { get; }
        public PairingState State { get; private set; }

        /// Connects to a Studio where the user has opened pairing. Takes up to some seconds. Throws IOException, which is a RefusedException if
        /// pairing is closed there or busy.
        public static Pairing Connect(string host, int port, Identity me, DeviceKind kind)
        {
            if (kind == DeviceKind.Studio)
                throw new ArgumentException("A Studio does not connect.");
            var client = Sockets.Connect(host, port);
            try
            {
                var pairing = new Pairing(Frames.Connect(client.GetStream(), me, true), me, kind);
                client.ReceiveTimeout = Seconds * 1000;
                new Thread(pairing.Listen) { IsBackground = true, Name = "Vistara pairing" }.Start();
                return pairing;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        internal static byte[] Commitment(byte[] hash, byte[] studio) => Bytes.Hash(Bytes.Ascii("vistara pairing commitment"), hash, studio);

        internal static string CodeOf(byte[] hash, byte[] device, byte[] studio) =>
            (BinaryPrimitives.ReadUInt64BigEndian(Bytes.Hash(Bytes.Ascii("vistara pairing code"), hash, device, studio)) % 1_000_000)
                .ToString("D6", CultureInfo.InvariantCulture);

        /// The user has compared the codes.
        public void Answer(bool same)
        {
            lock (gate)
            {
                if (State != PairingState.Comparing)
                    return;
                try
                {
                    frames.Write(same ? new byte[] { 1, (byte)kind } : new byte[] { 0 });
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException)
                {
                    same = false;
                }
                mine = same;
                State = same ? PairingState.Waiting : PairingState.Failed;
                Settle();
            }
        }

        /// Waits for the answer on the other device.
        internal void Listen()
        {
            DeviceKind? answer = null;
            try
            {
                var frame = frames.Read();
                // A Studio pairs with devices and a device with a Studio, never two of a kind.
                if (frame.Length == 2 && frame[0] == 1 && frame[1] <= (byte)DeviceKind.Phone && (frame[1] == 0) != (kind == DeviceKind.Studio))
                    answer = (DeviceKind)frame[1];
            }
            catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
            {
            }
            lock (gate)
            {
                theirs = answer;
                if (answer == null && State != PairingState.Paired)
                    State = PairingState.Failed;
                Settle();
            }
        }

        void Settle()
        {
            if (State == PairingState.Waiting && mine && theirs != null)
            {
                try
                {
                    me.Add(frames.Remote, theirs.Value);
                    State = PairingState.Paired;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    State = PairingState.Failed;
                }
            }
            if (State == PairingState.Paired || State == PairingState.Failed)
                frames.Dispose();
        }

        byte[] ReadNumber()
        {
            var number = frames.Read();
            return number.Length == Number ? number : throw new ProtocolException("Not a number of the pairing.");
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (State != PairingState.Paired)
                    State = PairingState.Failed;
                frames.Dispose();
            }
        }
    }
}
