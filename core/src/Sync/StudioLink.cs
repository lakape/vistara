using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Vistara.Core.Sync
{
    public enum LinkState
    {
        /// Looks for a paired Studio, again and again. The copy can be edited meanwhile.
        Searching,
        Connected,
        /// The Studio has removed this device.
        NotPaired,
        /// One of both apps is too old.
        OtherVersion,
    }

    /// Keeps a device in touch with its Studio and a copy of every project it has seen, each in its own project folder.
    /// Without a Studio the last copy is open and can be edited. Writes no log.
    public sealed class StudioLink : IDisposable
    {
        const int TickMilliseconds = 100;
        const int ShortestWait = 250;
        const int LongestWait = 5000;

        /// One project on this device.
        sealed class Copy
        {
            public Copy(ProjectFolder folder, SyncState state, Notices notices)
            {
                Folder = folder;
                Replica = new Replica(state, () => saver!.Changed(), notices);
                saver = new Saver(() => ProjectFolder.Replace(Path.Combine(folder.Path, SyncState.File), Json.Write(Replica.Snapshot()), null), notices);
                Assets = new AssetsToGet(folder, Replica);
            }

            readonly Saver saver;
            public ProjectFolder Folder { get; }
            public Replica Replica { get; }
            public AssetsToGet Assets { get; }
            public void Close() => saver.Dispose();
        }

        readonly object gate = new object();
        readonly string root;
        readonly Identity identity;
        readonly string? address;
        readonly ConcurrentDictionary<string, bool> claims = new ConcurrentDictionary<string, bool>();
        readonly ConcurrentDictionary<string, Outgoing> scans = new ConcurrentDictionary<string, Outgoing>();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Thread[] threads;
        Copy? copy;
        Connection? connection;
        IPEndPoint? lastStudio;

        /// Copies go to folders in root. Address is what the user typed, "host" or "host:port", or null to search.
        public StudioLink(string root, Identity identity, string? address = null)
        {
            (this.root, this.identity, this.address) = (Path.GetFullPath(root), identity, address);
            if (address != null)
                Split(address);
            var newest = Copies.OrderByDescending(id => File.GetLastWriteTimeUtc(FileOf(id))).FirstOrDefault();
            if (newest != null)
                Show(newest);
            threads = new[] { new Thread(Run), new Thread(Tick) };
            foreach (var thread in threads)
            {
                thread.IsBackground = true;
                thread.Name = "Vistara link";
                thread.Start();
            }
        }

        public Notices Notices { get; } = new Notices();
        public LinkState State { get; private set; }

        volatile string? typed;
        /// Also tried, for networks where nobody answers to a search. Null for none.
        public string? Typed
        {
            get => typed;
            set
            {
                if (value != null)
                    Split(value);
                typed = value;
            }
        }

        /// Null until this device has seen a project. Changes when the Studio opens another one.
        public SharedProject? Shared => copy is { } open && open.Replica.HasState ? open.Replica : null;
        public ProjectFolder? Folder => copy?.Folder;

        /// Own edits that the Studio has not saved yet.
        public int Waiting => copy?.Replica.Waiting ?? 0;

        /// Ids of the projects on this device.
        public IReadOnlyList<string> Copies => Directory.Exists(root)
            ? Directory.GetDirectories(root).Select(d => Path.GetFileName(d)!).Where(id => Rules.IsId(id) && File.Exists(FileOf(id))).ToArray()
            : Array.Empty<string>();

        /// Opens a copy while there is no Studio. False if one is connected, because it decides which project is open.
        public bool Open(string id)
        {
            lock (gate)
            {
                if (connection != null || !Copies.Contains(id))
                    return false;
                Show(id);
                return true;
            }
        }

        /// Sends a complete scan, now or as soon as there is a Studio, and goes on after interruptions. The notices say when it has arrived.
        /// Reads every file once first, so call it in the background. After a restart of the app, call it again: what the Studio has is not sent twice.
        public void SendScan(string folder)
        {
            var scan = new Outgoing(folder);
            scans[scan.Offer.Id] = scan;
            lock (gate)
                if (State == LinkState.Connected)
                    connection?.Send(scan.Offer);
        }

        /// From 0 to 1, or null if this scan is not on its way.
        public double? ScanProgress(string id) => scans.TryGetValue(id, out var scan) ? scan.Progress : (double?)null;

        string FileOf(string id) => Path.Combine(root, id, SyncState.File);

        void Show(string id)
        {
            if (copy?.Replica.Id == id)
                return;
            copy?.Close();
            copy = null;
            var state = new SyncState { Project = id };
            var file = FileOf(id);
            if (File.Exists(file))
            {
                try
                {
                    state = Json.Read<SyncState>(File.ReadAllText(file)) with { Project = id };
                    copy = new Copy(new ProjectFolder(Path.Combine(root, id)), state, Notices);
                    return;
                }
                catch (FormatException)
                {
                    // Kept for a look at it. The Studio sends the project again.
                    File.Delete(file + ".damaged");
                    File.Move(file, file + ".damaged");
                    state = new SyncState { Project = id };
                }
            }
            copy = new Copy(new ProjectFolder(Path.Combine(root, id)), state, Notices);
        }

        /// Throws FormatException if it is neither "host" nor "host:port".
        public static (string Host, int Port) Split(string address)
        {
            var parts = address.Trim().Split(':');
            var port = StudioServer.DefaultPort;
            if (parts.Length > 2 || parts[0].Length == 0
                || (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > ushort.MaxValue)))
                throw new FormatException("Not an address.");
            return (parts[0], port);
        }

        IEnumerable<(string Host, int Port)> Targets()
        {
            if (address != null)
                return new[] { Split(address) };
            IEnumerable<IPEndPoint> found = Array.Empty<IPEndPoint>();
            try
            {
                found = Discovery.Find();
            }
            catch (SocketException)
            {
                // No network.
            }
            if (lastStudio != null)
                found = found.Append(lastStudio).Distinct();
            var all = found.Select(e => (Host: e.Address.ToString(), e.Port));
            return (typed is { } also ? all.Append(Split(also)) : all).Distinct();
        }

        void Run()
        {
            var wait = ShortestWait;
            while (!stop.WaitOne(wait))
            {
                wait = Math.Min(LongestWait, wait * 2);
                foreach (var (host, port) in Targets())
                {
                    if (Follow(host, port))
                    {
                        wait = ShortestWait;
                        break;
                    }
                    if (stop.WaitOne(0))
                        break;
                }
            }
        }

        /// Stays until the connection ends. False if there was no Studio for this device.
        bool Follow(string host, int port)
        {
            var opened = false;
            Copy? used = null;
            TcpClient? client = null;
            try
            {
                client = Sockets.Connect(host, port);
                var frames = Frames.Connect(client.GetStream(), identity, false);
                using var link = new Connection(frames, Connection.MostFromStudio);
                lock (gate)
                {
                    if (stop.WaitOne(0))
                        return false;
                    connection = link;
                }
                link.Run(message =>
                {
                    switch (message)
                    {
                        case Unpaired _:
                            State = LinkState.NotPaired;
                            throw new ProtocolException("Not paired.");
                        case Open open:
                            if (opened || !Rules.IsId(open.Project))
                                throw new ProtocolException("Not a valid project.");
                            lock (gate)
                            {
                                if (stop.WaitOne(0))
                                    throw new ObjectDisposedException(nameof(StudioLink));
                                Show(open.Project);
                                used = copy!;
                                link.Files = new Transfer(used.Folder, claims, scans, link.SendFile, () => Clock.Milliseconds, Notices);
                                State = LinkState.Connected;
                                foreach (var scan in scans.Values)
                                    link.Send(scan.Offer);
                            }
                            opened = true;
                            lastStudio = (IPEndPoint)client.Client.RemoteEndPoint!;
                            used.Replica.Connect(open.Log, link.Send);
                            break;
                        // It goes on by itself.
                        case ScanWaits _:
                            break;
                        case ScanResult result:
                            if (scans.TryRemove(result.Id, out _))
                                Notices.Add(new Notice(result.Ok ? NoticeKind.ScanArrived : NoticeKind.ScanRefused, result.Id));
                            break;
                        default:
                            if (used == null)
                                throw new ProtocolException("The Studio has not said what is open.");
                            used.Replica.Receive(message);
                            break;
                    }
                });
            }
            catch (RefusedException e) when (e.Reason == Refusal.Version)
            {
                State = LinkState.OtherVersion;
            }
            catch (NewerFormatException)
            {
                State = LinkState.OtherVersion;
            }
            // Whatever went wrong, the next try starts from the beginning.
            catch (Exception)
            {
            }
            finally
            {
                client?.Dispose();
                used?.Replica.Disconnect();
                lock (gate)
                {
                    connection = null;
                    if (State == LinkState.Connected)
                        State = LinkState.Searching;
                }
            }
            return opened;
        }

        void Tick()
        {
            while (!stop.WaitOne(TickMilliseconds))
            {
                Connection? open;
                Copy? shown;
                lock (gate)
                    (open, shown) = (connection, copy);
                open?.Tick(() => shown?.Assets.Names() ?? Array.Empty<string>());
            }
        }

        /// Saves the copy. What the Studio has not got yet is sent the next time.
        public void Dispose()
        {
            stop.Set();
            lock (gate)
                connection?.Dispose();
            foreach (var thread in threads)
                // A thread that still waits for an answer from the network finds out later that it is over.
                thread.Join(1000);
            lock (gate)
                copy?.Close();
        }
    }
}
