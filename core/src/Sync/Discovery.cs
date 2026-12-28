using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace Vistara.Core.Sync
{
    /// Finds Studios with DNS service discovery over multicast (RFC 6762 and 6763), service _vistara._tcp.
    public static class Discovery
    {
        internal static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
        internal const int MulticastPort = 5353;
        const int Most = 32;

        /// Asks the local network and waits this long for answers. Anyone can answer: only the key of a paired Studio counts.
        public static IReadOnlyList<IPEndPoint> Find(int milliseconds = 500)
        {
            var found = new List<IPEndPoint>();
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            var query = Dns.Query();
            foreach (var address in LocalAddresses().DefaultIfEmpty(IPAddress.Any))
                SendTo(socket, query, address);
            var buffer = new byte[Dns.MostBytes];
            for (var end = Clock.Milliseconds + milliseconds; found.Count < Most;)
            {
                var left = end - Clock.Milliseconds;
                if (left <= 0)
                    break;
                try
                {
                    socket.ReceiveTimeout = (int)left;
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    var count = socket.ReceiveFrom(buffer, ref from);
                    if (Dns.ReadPort(buffer.AsSpan(0, count).ToArray()) is int port)
                        found.Add(new IPEndPoint(((IPEndPoint)from).Address, port));
                }
                catch (SocketException)
                {
                    // The time is up, or one of the networks refused.
                }
            }
            return found.Distinct().ToArray();
        }

        internal static void SendTo(Socket socket, byte[] message, IPAddress through)
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, through.GetAddressBytes());
                socket.SendTo(message, new IPEndPoint(Group, MulticastPort));
            }
            catch (SocketException)
            {
                // This network has no multicast.
            }
        }

        internal static IReadOnlyList<IPAddress> LocalAddresses()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus != OperationalStatus.Down && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Distinct().ToArray();
            }
            catch (Exception e) when (e is NetworkInformationException || e is NotSupportedException || e is SocketException)
            {
                return Array.Empty<IPAddress>();
            }
        }
    }

    /// Answers whoever looks for a Studio. Says a random name that is new with every start, the address and the port.
    sealed class Announcer : IDisposable
    {
        const int RefreshMilliseconds = 10_000;
        const int MostAnswersPerSecond = 50;

        readonly string name = "vistara-" + Bytes.Hex(Bytes.Random(8));
        readonly int port;
        readonly Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        readonly HashSet<IPAddress> joined = new HashSet<IPAddress>();
        volatile bool stopped;

        /// Throws SocketException if the port cannot be shared. Then the address has to be typed.
        public Announcer(int port)
        {
            this.port = port;
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, Discovery.MulticastPort));
                socket.ReceiveTimeout = 1000;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            new Thread(Run) { IsBackground = true, Name = "Vistara discovery" }.Start();
        }

        void Run()
        {
            var buffer = new byte[Dns.MostBytes];
            var refresh = 0L;
            var second = 0L;
            var answers = 0;
            while (!stopped)
            {
                try
                {
                    var now = Clock.Milliseconds;
                    if (now >= refresh)
                    {
                        Join();
                        refresh = now + RefreshMilliseconds;
                    }
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    var count = socket.ReceiveFrom(buffer, ref from);
                    if (now / 1000 != second)
                        (second, answers) = (now / 1000, 0);
                    var asked = buffer.AsSpan(0, count).ToArray();
                    if (!Dns.AsksFor(asked, name) || ++answers > MostAnswersPerSecond)
                        continue;
                    var asker = (IPEndPoint)from;
                    var here = AddressTowards(asker);
                    if (asker.Port == Discovery.MulticastPort)
                        Discovery.SendTo(socket, Dns.Answer(name, here, port), here);
                    else
                        socket.SendTo(Dns.AnswerDirectly(asked, name, here, port), asker);
                }
                catch (SocketException e)
                {
                    // Nobody asked for a second. Everything else is a network that is gone for a moment.
                    if (e.SocketErrorCode != SocketError.TimedOut && e.SocketErrorCode != SocketError.WouldBlock)
                        Thread.Sleep(100);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        /// Networks come and go while the Studio runs.
        void Join()
        {
            var addresses = Discovery.LocalAddresses();
            joined.IntersectWith(addresses);
            foreach (var address in addresses.Where(joined.Add).ToArray())
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Discovery.Group, address));
                }
                catch (SocketException)
                {
                    // Already a member.
                }
                Discovery.SendTo(socket, Dns.Answer(name, address, port), address);
            }
        }

        static IPAddress AddressTowards(IPEndPoint asker)
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            // Sends nothing: only chooses the route.
            probe.Connect(asker);
            return ((IPEndPoint)probe.LocalEndPoint!).Address;
        }

        public void Dispose()
        {
            if (stopped)
                return;
            stopped = true;
            try
            {
                foreach (var address in Discovery.LocalAddresses())
                    Discovery.SendTo(socket, Dns.Answer(name, address, port, true), address);
            }
            catch (ObjectDisposedException)
            {
            }
            socket.Dispose();
        }
    }

    /// The few DNS messages that are needed.
    static class Dns
    {
        public const int MostBytes = 9000;
        const string Service = "_vistara._tcp.local";
        const int A = 1, Ptr = 12, Txt = 16, Srv = 33, Any = 255;
        const int Internet = 1;
        /// In a question: answer me directly. In an answer: forget what you knew.
        const int Flag = 0x8000;
        const int IsAnswer = 0x8400;

        public static byte[] Query() => Write(0, 0, 1, 0, w => Question(w, Service, Ptr, Internet | Flag));

        /// To everyone. Gone tells them that the Studio has closed.
        public static byte[] Answer(string name, IPAddress address, int port, bool gone = false) =>
            Write(0, IsAnswer, 0, 4, w => Records(w, name, address, port, gone ? 0 : 120, Internet | Flag));

        /// To someone who does not listen to the group.
        public static byte[] AnswerDirectly(byte[] query, string name, IPAddress address, int port) =>
            Write(query[0] << 8 | query[1], IsAnswer, 1, 4, w =>
            {
                Question(w, Service, Ptr, Internet);
                Records(w, name, address, port, 10, Internet);
            });

        public static bool AsksFor(byte[] message, string name)
        {
            try
            {
                var reader = new Reader(message);
                reader.Number(2);
                if ((reader.Number(2) & 0x8000) != 0)
                    return false;
                var questions = reader.Number(2);
                reader.Skip(6);
                for (var i = 0; i < questions; i++)
                {
                    var asked = reader.Name();
                    var type = reader.Number(2);
                    reader.Skip(2);
                    if ((Is(asked, Service) && (type == Ptr || type == Any))
                        || (Is(asked, name + "." + Service) && (type == Srv || type == Txt || type == Any))
                        || (Is(asked, name + ".local") && (type == A || type == Any)))
                        return true;
                }
            }
            catch (FormatException)
            {
            }
            return false;
        }

        /// The port of a Studio, or null if the message is about something else.
        public static int? ReadPort(byte[] message)
        {
            try
            {
                var reader = new Reader(message);
                reader.Skip(2);
                if ((reader.Number(2) & 0x8000) == 0)
                    return null;
                var questions = reader.Number(2);
                var records = reader.Number(2) + reader.Number(2) + reader.Number(2);
                for (var i = 0; i < questions; i++)
                {
                    reader.Name();
                    reader.Skip(4);
                }
                for (var i = 0; i < records; i++)
                {
                    var name = reader.Name();
                    var type = reader.Number(2);
                    reader.Skip(6);
                    var length = reader.Number(2);
                    if (type != Srv || !name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase))
                    {
                        reader.Skip(length);
                        continue;
                    }
                    reader.Skip(4);
                    var port = reader.Number(2);
                    return port == 0 ? (int?)null : port;
                }
            }
            catch (FormatException)
            {
            }
            return null;
        }

        static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static byte[] Write(int id, int flags, int questions, int answers, Action<MemoryStream> body)
        {
            var stream = new MemoryStream();
            foreach (var number in new[] { id, flags, questions, answers, 0, 0 })
                Number(stream, number, 2);
            body(stream);
            return stream.ToArray();
        }

        static void Question(Stream stream, string name, int type, int kind)
        {
            Name(stream, name);
            Number(stream, type, 2);
            Number(stream, kind, 2);
        }

        static void Records(MemoryStream stream, string name, IPAddress address, int port, int seconds, int kind)
        {
            var instance = name + "." + Service;
            // Many Studios share the name of the service, so nobody forgets the others because of this one.
            Record(Service, Ptr, Internet, s => Name(s, instance));
            Record(instance, Srv, kind, s =>
            {
                Number(s, 0, 4);
                Number(s, port, 2);
                Name(s, name + ".local");
            });
            Record(instance, Txt, kind, s => s.WriteByte(0));
            Record(name + ".local", A, kind, s => s.Write(address.GetAddressBytes(), 0, 4));

            void Record(string of, int type, int kindOf, Action<Stream> write)
            {
                Question(stream, of, type, kindOf);
                Number(stream, seconds, 4);
                var data = new MemoryStream();
                write(data);
                Number(stream, (int)data.Length, 2);
                data.WriteTo(stream);
            }
        }

        static void Name(Stream stream, string name)
        {
            foreach (var label in name.Split('.'))
            {
                stream.WriteByte((byte)label.Length);
                stream.Write(Bytes.Ascii(label), 0, label.Length);
            }
            stream.WriteByte(0);
        }

        static void Number(Stream stream, int number, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                stream.WriteByte((byte)(number >> 8 * i));
        }

        sealed class Reader
        {
            readonly byte[] message;
            int at;

            public Reader(byte[] message) => this.message = message;

            public void Skip(int count) => at += count;

            public int Number(int count)
            {
                var number = 0;
                for (var i = 0; i < count; i++)
                    number = number << 8 | Byte(at++);
                return number;
            }

            public string Name()
            {
                var labels = new List<string>();
                var place = at;
                var jumped = false;
                // A name has at most 127 labels. This also ends a message that points at itself.
                for (var steps = 0; steps < 128; steps++)
                {
                    var length = Byte(place++);
                    if (length >= 0xC0)
                    {
                        var target = (length & 0x3F) << 8 | Byte(place++);
                        if (!jumped)
                            at = place;
                        (place, jumped) = (target, true);
                        continue;
                    }
                    if (length == 0)
                    {
                        if (!jumped)
                            at = place;
                        return string.Join(".", labels);
                    }
                    if (place + length > message.Length)
                        break;
                    labels.Add(System.Text.Encoding.UTF8.GetString(message, place, length));
                    place += length;
                }
                throw new FormatException("Not a name.");
            }

            byte Byte(int place) => place < message.Length ? message[place] : throw new FormatException("The message is too short.");
        }
    }
}
