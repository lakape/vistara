using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Vistara.Core.Sync
{
    /// A scan on its way to the Studio.
    sealed class Outgoing
    {
        readonly string folder;
        readonly Dictionary<string, long> before = new Dictionary<string, long>();
        readonly long total;
        long sent;

        /// Reads every file once for its hash.
        public Outgoing(string folder)
        {
            this.folder = folder;
            var scan = ProjectFolder.ReadScan(folder);
            var files = new List<ScanFile>();
            foreach (var name in Transfer.FilesOf(scan))
            {
                using var file = Transfer.Read(PathOf(name));
                using var sha = SHA256.Create();
                files.Add(new ScanFile { Name = name, Size = file.Length, Hash = Bytes.Hex(sha.ComputeHash(file)) });
                before[name] = total;
                total += file.Length;
            }
            Offer = new ScanOffer { Id = scan.Id, Files = files };
            if (files.Count > Transfer.MostScanFiles)
                throw new FormatException("The scan has too many files.");
        }

        public ScanOffer Offer { get; }

        /// From 0 to 1.
        public double Progress => (double)sent / total;

        public string? Find(string name) => before.ContainsKey(name) ? PathOf(name) : null;

        public void Asked(string name, long from) => sent = Math.Max(sent, before[name] + from);

        string PathOf(string name) => Path.Combine(folder, name);
    }

    /// Files in both directions on one connection. Whoever needs a file asks for it piece by piece, so nobody is sent more than
    /// they asked for, and after an interruption the next piece is simply asked for. Runs on a single thread.
    sealed class Transfer : IDisposable
    {
        public const int Piece = 60 * 1024;
        /// Open requests. Fewer when the answers are slow, so that edits do not wait behind files.
        public const int MostAsked = 16;
        const int SlowMilliseconds = 50;

        const long MostAsset = 256L << 20;
        const long MostScanFile = 4L << 30;
        const long MostScan = 16L << 30;
        const long MostScanJson = 16L << 20;
        public const int MostScanFiles = 10_000;
        const int MostOffers = 16;
        const int RetryMilliseconds = 10_000;
        const int NotThereMilliseconds = 1000;

        static readonly Regex Hash = new Regex(@"^[0-9a-f]{64}\z");

        sealed class Item
        {
            public string? Scan;
            public string Name = "";
            public string Path = "";
            public string Hash = "";
            public long Size = -1;
            /// The next piece to ask for.
            public long At;
            public bool Asked;
            public bool Dropped;
            public int Tries;
            public string Part => Path + ".part";
        }

        sealed class Incoming
        {
            public ScanOffer Offer = new ScanOffer();
            public int Left;
            public bool Started;
        }

        readonly ProjectFolder folder;
        readonly ConcurrentDictionary<string, bool> claims;
        readonly IReadOnlyDictionary<string, Outgoing> outgoing;
        readonly Action<object> send;
        readonly Func<long> clock;
        readonly Notices notices;

        readonly LinkedList<Item> items = new LinkedList<Item>();
        readonly Queue<(Item Item, long From, int Count, long At)> asked = new Queue<(Item, long, int, long)>();
        readonly Dictionary<string, Incoming> scans = new Dictionary<string, Incoming>();
        readonly HashSet<string> mine = new HashSet<string>();
        readonly Dictionary<string, long> notBefore = new Dictionary<string, long>();
        double window = 4;
        Item? next;
        long stoppedUntil;

        Item? writing;
        FileStream? target;
        SHA256? hash;

        string? servedPath;
        FileStream? served;

        /// Claims is shared by all connections, so that 2 of them never write the same file.
        public Transfer(ProjectFolder folder, ConcurrentDictionary<string, bool> claims, IReadOnlyDictionary<string, Outgoing> outgoing,
            Action<object> send, Func<long> clock, Notices notices) =>
            (this.folder, this.claims, this.outgoing, this.send, this.clock, this.notices) = (folder, claims, outgoing, send, clock, notices);

        /// When the oldest unanswered request was sent.
        public long? WaitingSince => asked.TryPeek(out var first) ? first.At : (long?)null;

        /// Everything a scan consists of, scan.json last.
        public static IEnumerable<string> FilesOf(Scan scan) =>
            (scan.HasMesh ? new[] { Scan.Mesh } : Array.Empty<string>())
                .Concat(scan.Frames.Select(f => f.Photo))
                .Concat(scan.Frames.Select(f => f.Depth).OfType<string>().Distinct())
                .Concat(scan.Loose ?? Array.Empty<string>())
                .Append("scan.json");

        /// Assets the project uses and the folder does not have.
        public static IEnumerable<string> MissingAssets(Project project, ProjectFolder folder) =>
            project.Furniture.SelectMany(f => new[] { f.Model, f.Photo }).Concat(project.Materials.Select(m => m.Texture))
                .OfType<string>().Distinct().Where(a => !File.Exists(folder.Asset(a)));

        public static FileStream Read(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        /// Call it every now and then with the assets that are missing.
        public void Tick(IEnumerable<string> missingAssets)
        {
            if (clock() < stoppedUntil)
                return;
            foreach (var scan in scans.Values.Where(s => !s.Started).ToArray())
                Start(scan);
            foreach (var name in missingAssets)
                if ((!notBefore.TryGetValue(name, out var time) || clock() >= time) && Claim(name))
                    // A model someone waits for comes before the rest of a scan.
                    items.AddFirst(new Item { Name = name, Path = folder.Asset(name), Hash = name.Substring(0, 64) });
            Ask();
        }

        public void Receive(object message)
        {
            switch (message)
            {
                case Get get:
                    Answer(get);
                    break;
                case Data data:
                    Take(data);
                    break;
                case Missing _:
                    TakeMissing();
                    break;
                case ScanOffer offer:
                    Take(offer);
                    break;
                default:
                    throw new ProtocolException("Not a message about files.");
            }
        }

        // Serving

        void Answer(Get get)
        {
            if (get.Count < 0 || get.Count > Piece || get.From < 0)
                throw new ProtocolException("A request is out of range.");
            var path = get.Scan == null ? Rules.IsAsset(get.Name) ? folder.Asset(get.Name) : null
                : outgoing.TryGetValue(get.Scan, out var scan) ? scan.Find(get.Name) : null;
            object answer = new Missing();
            if (path != null)
            {
                try
                {
                    if (path != servedPath)
                    {
                        served?.Dispose();
                        (served, servedPath) = (null, null);
                        (served, servedPath) = (Read(path), path);
                    }
                    var content = new byte[Math.Max(0, Math.Min(get.Count, served!.Length - get.From))];
                    served.Position = Math.Min(get.From, served.Length);
                    for (var at = 0; at < content.Length;)
                    {
                        var read = served.Read(content, at, content.Length - at);
                        if (read == 0)
                            throw new EndOfStreamException();
                        at += read;
                    }
                    answer = new Data { From = get.From, Size = served.Length, Content = content };
                    if (get.Scan != null)
                        outgoing[get.Scan].Asked(get.Name, get.From + content.Length);
                }
                catch (Exception e) when (IsStorage(e))
                {
                }
            }
            send(answer);
        }

        // Fetching

        void Take(ScanOffer offer)
        {
            if (!IsAcceptable(offer) || (!scans.ContainsKey(offer.Id) && scans.Count >= MostOffers))
            {
                send(new ScanResult { Id = Rules.IsId(offer.Id) ? offer.Id : "", Reason = IsAcceptable(offer) ? (ScanProblem?)null : ScanProblem.Unfit });
                return;
            }
            if (scans.ContainsKey(offer.Id))
                return;
            var scan = new Incoming { Offer = offer };
            scans.Add(offer.Id, scan);
            if (clock() >= stoppedUntil)
                Start(scan);
            else
                send(new ScanWaits { Id = offer.Id });
            Ask();
        }

        static bool IsAcceptable(ScanOffer offer) =>
            Rules.IsId(offer.Id)
            && offer.Files.Count <= MostScanFiles
            && offer.Files.All(f => Rules.IsScanFile(f.Name) && Hash.IsMatch(f.Hash) && f.Size > 0 && f.Size <= (f.Name == "scan.json" ? MostScanJson : MostScanFile))
            && offer.Files.Select(f => f.Name).Distinct().Count() == offer.Files.Count
            && offer.Files.Any(f => f.Name == "scan.json")
            && offer.Files.Sum(f => f.Size) <= MostScan;

        void Start(Incoming scan)
        {
            var id = scan.Offer.Id;
            var there = Path.Combine(folder.ScanFolder(id), "scan.json");
            if (File.Exists(there))
            {
                bool same;
                try
                {
                    same = HashOf(there) == scan.Offer.Files.First(f => f.Name == "scan.json").Hash;
                }
                catch (Exception e) when (IsStorage(e))
                {
                    // The next tick tries again.
                    return;
                }
                // Another phone can have used the id. "Arrived" would let it delete a scan that is nowhere else.
                scans.Remove(id);
                send(new ScanResult { Id = id, Ok = same, Reason = same ? (ScanProblem?)null : ScanProblem.Taken });
                return;
            }
            // Another connection may still be busy with it. The next tick tries again.
            if (!Claim(ClaimOf(id)))
                return;
            scan.Started = true;
            scan.Left = scan.Offer.Files.Count;
            foreach (var file in scan.Offer.Files.OrderBy(f => f.Name == "scan.json"))
                items.AddLast(new Item { Scan = id, Name = file.Name, Path = Path.Combine(Unfinished(id), file.Name), Hash = file.Hash, Size = file.Size });
        }

        void Ask()
        {
            while (asked.Count < (int)window && clock() >= stoppedUntil)
            {
                if (next == null)
                {
                    if (items.Count == 0)
                        return;
                    next = items.First.Value;
                    items.RemoveFirst();
                    try
                    {
                        if (IsThere(next))
                        {
                            var there = next;
                            next = null;
                            Finish(there);
                            continue;
                        }
                    }
                    catch (Exception e) when (IsStorage(e))
                    {
                        Stop();
                        return;
                    }
                }
                // The first answer says how large the file is.
                if (next.Size < 0 && next.Asked)
                    return;
                var count = next.Size < 0 ? Piece : (int)Math.Min(Piece, next.Size - next.At);
                send(new Get { Scan = next.Scan, Name = next.Name, From = next.At, Count = count });
                asked.Enqueue((next, next.At, count, clock()));
                next.Asked = true;
                next.At += count;
                if (next.Size >= 0 && next.At >= next.Size)
                    next = null;
            }
        }

        /// Whether the whole file is there with the right content. If not, says where to go on.
        static bool IsThere(Item item)
        {
            if (File.Exists(item.Path))
            {
                if (item.Scan == null || HashOf(item.Path) == item.Hash)
                    return true;
                File.Delete(item.Path);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
            var part = new FileInfo(item.Part);
            item.At = part.Exists ? part.Length : 0;
            if (item.Size >= 0 && item.At > item.Size)
            {
                part.Delete();
                item.At = 0;
            }
            return false;
        }

        void TakeMissing()
        {
            if (!asked.TryDequeue(out var request))
                throw new ProtocolException("An answer without a request.");
            if (!request.Item.Dropped)
                GiveUp(request.Item, NotThereMilliseconds);
            Ask();
        }

        void Take(Data data)
        {
            if (!asked.TryDequeue(out var request))
                throw new ProtocolException("An answer without a request.");
            window = clock() - request.At > SlowMilliseconds ? Math.Max(1, window * 0.8) : Math.Min(MostAsked, window + 0.25);
            var item = request.Item;
            if (!item.Dropped)
            {
                if (data.Size < 0 || data.From != request.From)
                    throw new ProtocolException("An answer does not match its request.");
                if (data.Size > (item.Scan == null ? MostAsset : MostScanFile) || (item.Size >= 0 && item.Size != data.Size))
                    GiveUp(item, RetryMilliseconds);
                else
                {
                    try
                    {
                        Store(item, request.From, request.Count, data);
                    }
                    catch (Exception e) when (IsStorage(e) && !(e is ProtocolException))
                    {
                        Stop();
                    }
                }
            }
            Ask();
        }

        void Store(Item item, long from, int count, Data data)
        {
            if (from > data.Size)
            {
                Again(item);
                return;
            }
            if (data.Content.Length != Math.Min(count, data.Size - from))
                throw new ProtocolException("An answer does not match its request.");
            if (item.Size < 0)
            {
                item.Size = data.Size;
                if (item.At >= item.Size && next == item)
                    next = null;
            }
            if (writing != item)
                OpenTarget(item, from);
            target!.Write(data.Content, 0, data.Content.Length);
            hash!.TransformBlock(data.Content, 0, data.Content.Length, null, 0);
            if (target.Position < item.Size)
                return;

            target.Flush(true);
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var right = Bytes.Hex(hash.Hash!) == item.Hash;
            CloseTarget();
            if (!right)
            {
                Again(item);
                return;
            }
            File.Move(item.Part, item.Path);
            Finish(item);
        }

        void OpenTarget(Item item, long from)
        {
            CloseTarget();
            (writing, hash) = (item, SHA256.Create());
            target = new FileStream(item.Part, FileMode.OpenOrCreate, FileAccess.ReadWrite);
            if (target.Length != from)
                throw new IOException("The file has changed.");
            var buffer = new byte[Piece];
            for (int read; (read = target.Read(buffer, 0, buffer.Length)) > 0;)
                hash.TransformBlock(buffer, 0, read, null, 0);
        }

        void CloseTarget()
        {
            target?.Dispose();
            hash?.Dispose();
            (writing, target, hash) = (null, null, null);
        }

        /// The content was wrong, for example because the file changed between 2 connections.
        void Again(Item item)
        {
            CloseTarget();
            File.Delete(item.Part);
            Drop(item);
            if (item.Tries >= 2)
            {
                GiveUp(item, RetryMilliseconds);
                return;
            }
            items.AddFirst(new Item
            {
                Scan = item.Scan,
                Name = item.Name,
                Path = item.Path,
                Hash = item.Hash,
                Size = item.Scan == null ? -1 : item.Size,
                Tries = item.Tries + 1,
            });
        }

        void Finish(Item item)
        {
            if (item.Scan == null)
            {
                Unclaim(item.Name);
                return;
            }
            var scan = scans[item.Scan];
            if (--scan.Left > 0)
                return;
            var folderOf = Unfinished(item.Scan);
            if (ProblemOf(folderOf, scan.Offer) is { } problem)
            {
                Refuse(item.Scan, problem);
                return;
            }
            Directory.Move(folderOf, folder.ScanFolder(item.Scan));
            scans.Remove(item.Scan);
            Unclaim(ClaimOf(item.Scan));
            notices.Add(new Notice(NoticeKind.ScanArrived, item.Scan));
            send(new ScanResult { Id = item.Scan, Ok = true });
        }

        static ScanProblem? ProblemOf(string path, ScanOffer offer)
        {
            try
            {
                var scan = ProjectFolder.ReadScan(path);
                return scan.Id == offer.Id && new HashSet<string>(FilesOf(scan)).SetEquals(offer.Files.Select(f => f.Name)) ? (ScanProblem?)null : ScanProblem.Damaged;
            }
            catch (NewerFormatException)
            {
                return ScanProblem.Newer;
            }
            catch (Exception e) when (e is FormatException || e is NullReferenceException || e is ArgumentException)
            {
                return ScanProblem.Damaged;
            }
        }

        void GiveUp(Item item, int milliseconds)
        {
            if (item.Scan != null)
            {
                Refuse(item.Scan, ScanProblem.Damaged);
                return;
            }
            Drop(item);
            notBefore[item.Name] = clock() + milliseconds;
            Unclaim(item.Name);
        }

        void Refuse(string id, ScanProblem reason)
        {
            foreach (var item in items.Concat(asked.Select(a => a.Item)).Append(next).Append(writing).OfType<Item>().Where(i => i.Scan == id).ToArray())
                Drop(item);
            try
            {
                if (Directory.Exists(Unfinished(id)))
                    Directory.Delete(Unfinished(id), true);
            }
            catch (Exception e) when (IsStorage(e))
            {
            }
            scans.Remove(id);
            Unclaim(ClaimOf(id));
            notices.Add(new Notice(NoticeKind.ScanRefused, id));
            send(new ScanResult { Id = id, Reason = reason });
        }

        void Drop(Item item)
        {
            item.Dropped = true;
            items.Remove(item);
            if (next == item)
                next = null;
            if (writing == item)
                CloseTarget();
        }

        /// The disk is full or gone. What has arrived stays, and a later tick goes on from there.
        void Stop()
        {
            foreach (var item in items.Concat(asked.Select(a => a.Item)).Append(next).Append(writing).OfType<Item>().ToArray())
                Drop(item);
            foreach (var claim in mine.ToArray())
                Unclaim(claim);
            foreach (var scan in scans.Values)
                scan.Started = false;
            stoppedUntil = clock() + RetryMilliseconds;
            notices.Add(new Notice(NoticeKind.StorageFailed));
            foreach (var scan in scans.Keys)
                send(new ScanWaits { Id = scan });
        }

        /// A dot is not allowed in the id of a scan, so this folder is never taken for one.
        string Unfinished(string id) => folder.ScanFolder(id) + ".part";

        static string ClaimOf(string scan) => "scan " + scan;

        bool Claim(string what) => !mine.Contains(what) && claims.TryAdd(what, true) && mine.Add(what);

        void Unclaim(string what)
        {
            if (mine.Remove(what))
                claims.TryRemove(what, out _);
        }

        static string HashOf(string path)
        {
            using var file = Read(path);
            using var sha = SHA256.Create();
            return Bytes.Hex(sha.ComputeHash(file));
        }

        static bool IsStorage(Exception e) => e is IOException || e is UnauthorizedAccessException;

        public void Dispose()
        {
            CloseTarget();
            served?.Dispose();
            foreach (var claim in mine.ToArray())
                Unclaim(claim);
        }
    }
}
