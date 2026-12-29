using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Vistara.Core.Sync
{
    /// Shares one open project from the Studio with all paired devices, and saves it. Writes no log.
    public sealed class StudioServer : IDisposable
    {
        public const int DefaultPort = 45832;

        const int TickMilliseconds = 100;
        /// Connections that have not proved who they are. The oldest makes room, so silent ones cannot keep a paired device out.
        const int MostWaiting = 32;
        const int MostWaitingPerAddress = 8;
        const int HandshakeMilliseconds = 10_000;
        const int AcceptMilliseconds = 20;

        static readonly ConcurrentDictionary<string, Outgoing> NoScans = new ConcurrentDictionary<string, Outgoing>();

        readonly object gate = new object();
        readonly ProjectFolder folder;
        readonly Identity identity;
        readonly Hub hub;
        readonly Saver saver;
        readonly AssetsToGet assets;
        readonly TcpListener listener;
        readonly Announcer? announcer;
        readonly ConcurrentDictionary<string, bool> claims = new ConcurrentDictionary<string, bool>();
        readonly List<(TcpClient Client, IPAddress Address, long Since)> waiting = new List<(TcpClient, IPAddress, long)>();
        readonly Dictionary<string, (Connection Connection, int Number)> connections = new Dictionary<string, (Connection, int)>();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        long pairingUntil;
        bool stopped;

        /// Nobody else may write project.json while this runs. If the port is taken, another one is used.
        public StudioServer(ProjectFolder folder, Identity identity, int port = DefaultPort, bool announce = true)
        {
            (this.folder, this.identity) = (folder, identity);
            var savedSeq = 0L;
            hub = new Hub(IdOf(folder), folder.Load(), () => Clock.Milliseconds, () => saver!.Changed(), Notices);
            saver = new Saver(() =>
            {
                var (project, seq) = hub.Snapshot();
                if (seq == savedSeq)
                    return;
                folder.Save(project);
                savedSeq = seq;
                hub.Saved(seq);
            }, Notices);
            assets = new AssetsToGet(folder, hub);
            listener = Listen(port);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            if (announce)
            {
                try
                {
                    announcer = new Announcer(Port);
                }
                catch (SocketException)
                {
                    // Devices still get in with a typed address.
                }
            }
            new Thread(Accept) { IsBackground = true, Name = "Vistara connections" }.Start();
            new Thread(Tick) { IsBackground = true, Name = "Vistara time" }.Start();
        }

        public Notices Notices { get; } = new Notices();
        public SharedProject Shared => hub;
        public int Port { get; }
        public bool Announced => announcer != null;

        /// The current or last pairing, once a device has asked for it. Null until then.
        public Pairing? Pairing { get; private set; }

        /// Keys of the connected devices with their number in the project.
        public IReadOnlyDictionary<string, int> Connected
        {
            get
            {
                lock (gate)
                    return connections.ToDictionary(c => c.Key, c => c.Value.Number);
            }
        }

        /// Lets one new device in for 2 minutes.
        public void OpenPairing()
        {
            ClosePairing();
            lock (gate)
                pairingUntil = Clock.Milliseconds + Sync.Pairing.Seconds * 1000;
        }

        /// Lets the VR app on this computer in. The same user owns both keys, so there is no code to compare.
        public void PairHere(Identity other)
        {
            identity.Add(other.Key, DeviceKind.Headset);
            other.Add(identity.Key, DeviceKind.Studio);
        }

        public void ClosePairing()
        {
            Pairing? open;
            lock (gate)
            {
                (open, Pairing) = (Pairing, null);
                pairingUntil = 0;
            }
            open?.Dispose();
        }

        /// The device is disconnected at once and has to be paired again.
        public void Remove(string key)
        {
            identity.Remove(key);
            lock (gate)
                if (connections.TryGetValue(key, out var device))
                    device.Connection.Dispose();
        }

        static string IdOf(ProjectFolder folder)
        {
            var file = Path.Combine(folder.Path, SyncState.File);
            if (File.Exists(file))
            {
                var state = Json.Read<SyncState>(File.ReadAllText(file));
                if (state.State != null)
                    throw new FormatException("This is the copy of a device. It belongs to the project of a Studio.");
                if (Rules.IsId(state.Project))
                    return state.Project;
            }
            var id = Part.NewId();
            ProjectFolder.Replace(file, Json.Write(new SyncState { Project = id }), null);
            return id;
        }

        static TcpListener Listen(int port)
        {
            try
            {
                return Start(port);
            }
            catch (SocketException) when (port != 0)
            {
                return Start(0);
            }

            static TcpListener Start(int port)
            {
                var listener = new TcpListener(IPAddress.Any, port);
                listener.Start();
                return listener;
            }
        }

        void Accept()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    // Not every system wakes up a thread that waits for a connection when the port is closed.
                    if (!listener.Pending())
                    {
                        if (stop.WaitOne(AcceptMilliseconds))
                            return;
                        continue;
                    }
                    client = listener.AcceptTcpClient();
                }
                catch (Exception) when (stopped)
                {
                    return;
                }
                catch (Exception e) when (e is SocketException || e is InvalidOperationException)
                {
                    // For example no free file handles.
                    Thread.Sleep(TickMilliseconds);
                    continue;
                }
                try
                {
                    Wait(client);
                    new Thread(() => Serve(client)) { IsBackground = true, Name = "Vistara device" }.Start();
                }
                catch (Exception)
                {
                    client.Dispose();
                }
            }
        }

        void Wait(TcpClient client)
        {
            var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            var tooMany = new List<TcpClient>();
            lock (gate)
            {
                waiting.Add((client, address, Clock.Milliseconds));
                if (waiting.Count(w => w.Address.Equals(address)) > MostWaitingPerAddress)
                    tooMany.Add(waiting.First(w => w.Address.Equals(address)).Client);
                else if (waiting.Count > MostWaiting)
                    tooMany.Add(waiting[0].Client);
                waiting.RemoveAll(w => tooMany.Contains(w.Client));
            }
            foreach (var old in tooMany)
                old.Dispose();
        }

        bool StopWaiting(TcpClient client)
        {
            lock (gate)
                return waiting.RemoveAll(w => w.Client == client) > 0;
        }

        void Serve(TcpClient client)
        {
            var keep = false;
            try
            {
                Sockets.Prepare(client);
                var frames = Frames.Accept(client.GetStream(), identity, Refuse);
                if (frames.Pairs)
                    keep = Pair(client, frames);
                else if (identity.Knows(frames.Remote))
                    Share(client, frames);
                else
                    frames.Write(new byte[] { 0 }.Concat(Wire.Encode(new Unpaired())).ToArray());
            }
            // Whatever a device does ends its connection and nothing else.
            catch (Exception)
            {
            }
            finally
            {
                StopWaiting(client);
                if (!keep)
                    client.Dispose();
            }
        }

        Refusal Refuse(bool pairs)
        {
            if (!pairs)
                return Refusal.None;
            lock (gate)
                return Clock.Milliseconds >= pairingUntil ? Refusal.PairingClosed : Pairing != null ? Refusal.Busy : Refusal.None;
        }

        bool Pair(TcpClient client, Frames frames)
        {
            var pairing = new Pairing(frames, identity, DeviceKind.Studio);
            lock (gate)
            {
                if (Clock.Milliseconds >= pairingUntil || Pairing != null)
                    return false;
                Pairing = pairing;
            }
            StopWaiting(client);
            client.ReceiveTimeout = Sync.Pairing.Seconds * 1000;
            pairing.Listen();
            return true;
        }

        void Share(TcpClient client, Frames frames)
        {
            var key = frames.Remote;
            using var connection = new Connection(frames, Connection.MostFromDevice);
            using var files = new Transfer(folder, claims, NoScans, connection.SendFile, () => Clock.Milliseconds, Notices);
            connection.Files = files;
            Hub.Peer peer;
            lock (gate)
            {
                // Removed or closed in the meantime.
                if (stopped || !identity.Knows(key) || !StopWaiting(client))
                    return;
                if (connections.TryGetValue(key, out var old))
                    old.Connection.Dispose();
                peer = hub.Connect(key, connection.Send);
                connections[key] = (connection, peer.Number);
            }
            try
            {
                connection.Run(message => hub.Receive(peer, message));
            }
            finally
            {
                hub.Disconnect(peer);
                lock (gate)
                {
                    if (connections.TryGetValue(key, out var current) && current.Connection == connection)
                        connections.Remove(key);
                    Monitor.PulseAll(gate);
                }
            }
        }

        void Tick()
        {
            while (!stop.WaitOne(TickMilliseconds))
            {
                var now = Clock.Milliseconds;
                TcpClient[] late;
                Connection[] open;
                Pairing? pairing = null;
                lock (gate)
                {
                    late = waiting.Where(w => now - w.Since > HandshakeMilliseconds).Select(w => w.Client).ToArray();
                    waiting.RemoveAll(w => late.Contains(w.Client));
                    open = connections.Values.Select(c => c.Connection).ToArray();
                    if (Pairing?.State == PairingState.Paired)
                        pairingUntil = 0;
                    else if (pairingUntil != 0 && now >= pairingUntil)
                        (pairing, pairingUntil) = (Pairing, 0);
                }
                pairing?.Dispose();
                foreach (var client in late)
                    client.Dispose();
                hub.Tick();
                foreach (var connection in open)
                    connection.Tick(assets.Names);
            }
        }

        /// Saves, tells the devices and closes.
        public void Dispose()
        {
            lock (gate)
            {
                if (stopped)
                    return;
                stopped = true;
            }
            stop.Set();
            announcer?.Dispose();
            listener.Stop();
            ClosePairing();
            saver.Dispose();
            lock (gate)
            {
                foreach (var (client, _, _) in waiting)
                    client.Dispose();
                foreach (var (connection, _) in connections.Values)
                    connection.End();
                for (var end = Clock.Milliseconds + 1000; connections.Count > 0 && Clock.Milliseconds < end;)
                    Monitor.Wait(gate, 100);
                foreach (var (connection, _) in connections.Values)
                    connection.Dispose();
            }
        }
    }
}
