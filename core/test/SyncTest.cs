using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Vistara.Core;
using Vistara.Core.Sync;
using Xunit;
using Xunit.Abstractions;
using Dns = Vistara.Core.Sync.Dns;

public sealed class SyncTest(ITestOutputHelper output) : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;
    readonly List<IDisposable> open = [];

    public void Dispose()
    {
        open.Reverse();
        open.ForEach(o => o.Dispose());
        Directory.Delete(dir, true);
    }

    T Keep<T>(T part) where T : IDisposable
    {
        open.Add(part);
        return part;
    }

    static void Until(Func<bool> holds, string what, int seconds = 20)
    {
        var time = Stopwatch.StartNew();
        while (!holds())
        {
            Assert.True(time.Elapsed.TotalSeconds < seconds, "Took too long: " + what);
            Thread.Sleep(1);
        }
    }

    // Vectors

    sealed record Side(string Secret, string Public, string Ephemeral);
    sealed record FrameVector(string From, string Plain, string Frame);
    sealed record PairingVector(string Prologue, Side Device, Side Studio, string[] Handshake, string Hash,
        string StudioNumber, string DeviceNumber, string Commitment, string Code, FrameVector[] Frames);
    sealed record SessionVector(string Prologue, Side Device, Side Studio, string[] Handshake, string Hash, FrameVector[] Frames);
    sealed record MessageVector(int Kind, string Name, string From, string Content);

    static byte[] Counting(int first) => [.. Enumerable.Range(first, 32).Select(i => (byte)i)];

    static Side SideOf(int first) => new(Bytes.Hex(Counting(first)), Bytes.Hex(Handshake.PublicKey(Counting(first))), Bytes.Hex(Counting(first + 0x20)));

    static (string[] Messages, string Hash, Frames Device, MemoryStream DeviceOut, Frames Studio, MemoryStream StudioOut) Shake(byte[] prologue)
    {
        var device = new Handshake(true, prologue, Counting(0x00), Counting(0x20));
        var studio = new Handshake(false, prologue, Counting(0x80), Counting(0xA0));
        var messages = new[] { device.Write(), [], [] };
        studio.Read(messages[0]);
        device.Read(messages[1] = studio.Write());
        studio.Read(messages[2] = device.Write());
        Assert.Equal(device.Hash, studio.Hash);
        Assert.Equal(Handshake.PublicKey(Counting(0x00)), studio.Remote);
        Assert.Equal(Handshake.PublicKey(Counting(0x80)), device.Remote);
        var (deviceOut, studioOut) = (new MemoryStream(), new MemoryStream());
        var (deviceFrames, studioFrames) = (new Frames(deviceOut), new Frames(studioOut));
        var (s, r) = device.Split();
        deviceFrames.Secure(s, r);
        (s, r) = studio.Split();
        studioFrames.Secure(s, r);
        return ([.. messages.Select(Bytes.Hex)], Bytes.Hex(device.Hash), deviceFrames, deviceOut, studioFrames, studioOut);
    }

    static FrameVector Sent(string from, byte[] plain, Frames frames, MemoryStream stream)
    {
        stream.SetLength(0);
        frames.Write(plain);
        return new(from, Bytes.Hex(plain), Bytes.Hex(stream.ToArray()));
    }

    static string Fixture(string name, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "../../fixtures/invented/sync", name);

    // VISTARA_WRITE_FIXTURES=1 dotnet test writes them after a change of the protocol.
    [Fact]
    public void The_vectors_for_the_other_apps_match_the_protocol()
    {
        var prologue = Frames.Prologue(true);
        var p = Shake(prologue);
        var hash = Bytes.FromHex(p.Hash);
        var (studioNumber, deviceNumber) = (Counting(0xC0), Counting(0x40));
        var commitment = Pairing.Commitment(hash, studioNumber);
        var pairing = new PairingVector(Bytes.Hex(prologue), SideOf(0x00), SideOf(0x80), p.Messages, p.Hash,
            Bytes.Hex(studioNumber), Bytes.Hex(deviceNumber), Bytes.Hex(commitment), Pairing.CodeOf(hash, deviceNumber, studioNumber),
            [
                Sent("studio", commitment, p.Studio, p.StudioOut),
                Sent("device", deviceNumber, p.Device, p.DeviceOut),
                Sent("studio", studioNumber, p.Studio, p.StudioOut),
                Sent("device", [1, (byte)DeviceKind.Phone], p.Device, p.DeviceOut),
                Sent("studio", [1, (byte)DeviceKind.Studio], p.Studio, p.StudioOut),
            ]);

        prologue = Frames.Prologue(false);
        var s = Shake(prologue);
        byte[] Frame(object message) => [0, .. Wire.Encode(message)];
        var session = new SessionVector(Bytes.Hex(prologue), SideOf(0x00), SideOf(0x80), s.Messages, s.Hash,
            [
                Sent("studio", Frame(new Open { Project = "invented", Log = "log-1" }), s.Studio, s.StudioOut),
                Sent("device", Frame(new Join { Log = "log-1", Seq = 7 }), s.Device, s.DeviceOut),
                Sent("device", Frame(new Ping()), s.Device, s.DeviceOut),
            ]);

        var edit = new Edit { Id = "edit-1", Changes = [Change.Replace(Sample.Sofa, Sample.Sofa with { Position = new(1, 0.4, 1) })] };
        var messages = new (string From, object Message)[]
        {
            ("studio", new Open { Project = "invented", Log = "log-1" }),
            ("device", new Join { Log = "log-1", Seq = 7 }),
            ("studio", new Welcome { You = 1, Seq = 7, Saved = 6, Last = "edit-0" }),
            ("device", edit),
            ("studio", new Edited { Seq = 8, By = 1, Over = false, Edit = edit }),
            ("studio", new Refused { Id = "edit-1", Reason = RefusedFor.Held }),
            ("studio", new Saved { Seq = 8 }),
            ("device", new Hold { Part = "sofa" }),
            ("device", new Release { Part = "sofa" }),
            ("studio", new Held { Parts = new Dictionary<string, int> { ["sofa"] = 1 } }),
            ("both", new Drag { Part = "sofa", By = 1, Position = new(1, 0.4, 1), Size = Sample.Sofa.Size }),
            ("both", new Ping()),
            ("device", new ScanOffer { Id = "flat", Files = [new() { Name = "scan.json", Size = 5, Hash = Bytes.Hex(Bytes.Hash(Bytes.Ascii("scan\n"))) }] }),
            ("studio", new ScanResult { Id = "flat", Ok = true }),
            ("both", new Get { Scan = "flat", Name = "scan.json", From = 0, Count = Transfer.Piece }),
            ("both", new Data { From = 0, Size = 5, Content = Bytes.Ascii("scan\n") }),
            ("both", new Missing()),
            ("studio", new Unpaired()),
            ("studio", new ScanWaits { Id = "flat" }),
        }.Select(m =>
        {
            var bytes = Wire.Encode(m.Message);
            Assert.Equal(bytes, Wire.Encode(Wire.Decode(bytes)));
            return new MessageVector(bytes[0], m.Message.GetType().Name, m.From, m.Message is Data ? Bytes.Hex(bytes[1..]) : Encoding.UTF8.GetString(bytes[1..]));
        }).ToArray();
        Assert.Equal(Enumerable.Range(1, 19), messages.Select(m => m.Kind));

        foreach (var (file, content) in new (string, object)[] { ("pairing.json", pairing), ("session.json", session), ("messages.json", messages) })
        {
            if (Environment.GetEnvironmentVariable("VISTARA_WRITE_FIXTURES") == "1")
            {
                Directory.CreateDirectory(Fixture(""));
                File.WriteAllText(Fixture(file), Json.Write(content));
            }
            Assert.Equal(File.ReadAllText(Fixture(file)), Json.Write(content));
        }
    }

    /// From the public test vectors of the Noise library cacophony.
    [Fact]
    public void The_handshake_matches_another_implementation()
    {
        var prologue = Bytes.FromHex("4a6f686e2047616c74");
        var device = new Handshake(true, prologue, Bytes.FromHex("e61ef9919cde45dd5f82166404bd08e38bceb5dfdfded0a34c8df7ed542214d1"),
            Bytes.FromHex("893e28b9dc6ca8d611ab664754b8ceb7bac5117349a4439a6b0569da977c464a"));
        var studio = new Handshake(false, prologue, Bytes.FromHex("4a3acbfdb163dec651dfa3194dece676d437029c62a408b4c5ea9114246e4893"),
            Bytes.FromHex("bbdb4cdbd309f1a1f2e1456967fe288cadd6f712d65dc7b7793d5e63da6b375b"));
        var messages = new[]
        {
            ("4c756477696720766f6e204d69736573", "ca35def5ae56cec33dc2036731ab14896bc4c75dbb07a61f879f8e3afa4c79444c756477696720766f6e204d69736573"),
            ("4d757272617920526f746862617264", "95ebc60d2b1fa672c1f46a8aa265ef51bfe38e7ccb39ec5be34069f14480884381cbad1f276e038c48378ffce2b65285e08d6b68aaa3629a5a8639392490e5b9bd5269c2f1e4f488ed8831161f19b7815528f8982ffe09be9b5c412f8a0db50f8814c7194e83f23dbd8d162c9326ad"),
            ("462e20412e20486179656b", "c7195ffacac1307ff99046f219750fc47693e23c3cb08b89c2af808b444850a80ae475b9df0f169ae80a89be0865b57f58c9fea0d4ec82a286427402f113e4b6ae769a1d95941d49b25030"),
        };
        for (var i = 0; i < messages.Length; i++)
        {
            var (from, to) = i % 2 == 0 ? (device, studio) : (studio, device);
            var message = from.Write(Bytes.FromHex(messages[i].Item1));
            Assert.Equal(messages[i].Item2, Bytes.Hex(message));
            Assert.Equal(messages[i].Item1, Bytes.Hex(to.Read(message)));
        }
        Assert.Equal("c8e5f64e846193be2a834104c2a009868d6c9f3bd3c186299888b488b2f1f58e", Bytes.Hex(device.Hash));
        var plain = Bytes.FromHex("4361726c204d656e676572");
        var text = new byte[plain.Length + Cipher.Tag];
        studio.Split().Send.Encrypt(null, plain, 0, plain.Length, text, 0);
        Assert.Equal("96763ed773f8e47bb3712f0e29b3060ffc956ffc146cee53d5e1df", Bytes.Hex(text));
    }

    // Attacks

    [Theory]
    [InlineData("changed")]
    [InlineData("repeated")]
    [InlineData("left out")]
    [InlineData("swapped")]
    [InlineData("cut")]
    [InlineData("sent back")]
    public void Frames_only_arrive_as_they_were_sent(string attack)
    {
        var session = Shake(Frames.Prologue(false));
        var frames = Enumerable.Range(0, 3).Select(i => Bytes.FromHex(Sent("device", [0, (byte)i], session.Device, session.DeviceOut).Frame)).ToList();
        var back = Bytes.FromHex(Sent("studio", [0, 0], session.Studio, session.StudioOut).Frame);
        switch (attack)
        {
            case "changed": frames[1][5] ^= 1; break;
            case "repeated": frames[1] = frames[0]; break;
            case "left out": frames.RemoveAt(1); break;
            case "swapped": (frames[1], frames[2]) = (frames[2], frames[1]); break;
            case "cut": frames[1] = frames[1][..^1]; break;
            case "sent back": frames[1] = back; break;
        }
        // A second studio side with the same keys, now with something to read.
        var prologue = Frames.Prologue(false);
        var device = new Handshake(true, prologue, Counting(0x00), Counting(0x20));
        var studio = new Handshake(false, prologue, Counting(0x80), Counting(0xA0));
        studio.Read(device.Write());
        device.Read(studio.Write());
        studio.Read(device.Write());
        var reader = new Frames(new MemoryStream(frames.SelectMany(f => f).ToArray()));
        var (s, r) = studio.Split();
        reader.Secure(s, r);
        Assert.Equal([0, 0], reader.Read());
        Assert.ThrowsAny<IOException>(reader.Read);
    }

    [Fact]
    public void A_changed_handshake_fails()
    {
        for (var changed = 0; changed < 3; changed++)
        {
            var prologue = Frames.Prologue(true);
            var device = new Handshake(true, prologue, Counting(0x00));
            var studio = new Handshake(false, changed == 0 ? Frames.Prologue(false) : prologue, Counting(0x80));
            Assert.Throws<ProtocolException>(() =>
            {
                studio.Read(device.Write());
                var second = studio.Write();
                second[40] ^= (byte)(changed == 1 ? 1 : 0);
                device.Read(second);
                var third = device.Write();
                third[^1] ^= 1;
                studio.Read(third);
            });
        }
        // A key that makes every secret zero.
        Assert.Throws<ProtocolException>(() =>
        {
            var studio = new Handshake(false, [], Counting(0x80));
            studio.Read(new byte[32]);
            studio.Write();
        });
    }

    (Stream, Stream) Pipe()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var a = Keep(new TcpClient());
        a.Connect((IPEndPoint)listener.LocalEndpoint);
        return (a.GetStream(), Keep(listener.AcceptTcpClient()).GetStream());
    }

    Identity Device(string name) => Identity.Open(Path.Combine(dir, "keys", name));

    static (A, B) Both<A, B>(Func<A> a, Func<B> b)
    {
        var first = Task.Run(a);
        var second = Task.Run(b);
        Task.WaitAll([first, second], 10_000);
        return (first.Result, second.Result);
    }

    (Pairing Device, Pairing Studio) Pair(Identity device, Identity studio)
    {
        var (a, b) = Pipe();
        var (d, s) = Both(
            () => new Pairing(Frames.Connect(a, device, true), device, DeviceKind.Phone),
            () => new Pairing(Frames.Accept(b, studio, _ => Refusal.None), studio, DeviceKind.Studio));
        foreach (var side in new[] { d, s })
            new Thread(side.Listen) { IsBackground = true }.Start();
        return (d, s);
    }

    [Fact]
    public void Pairing_needs_a_yes_on_both_sides_and_survives_a_restart()
    {
        var (device, studio) = (Device("device"), Device("studio"));
        var (d, s) = Pair(device, studio);
        Assert.Matches("^[0-9]{6}$", d.Code);
        Assert.Equal(d.Code, s.Code);
        d.Answer(true);
        Assert.Equal(PairingState.Waiting, d.State);
        Assert.Empty(device.Paired);
        s.Answer(false);
        Until(() => d.State == PairingState.Failed, "the no");
        Assert.Empty(device.Paired);
        Assert.Empty(studio.Paired);

        (d, s) = Pair(device, studio);
        s.Answer(true);
        d.Answer(true);
        Until(() => d.State == PairingState.Paired && s.State == PairingState.Paired, "the yes");
        Assert.Equal(DeviceKind.Phone, Assert.Single(Device("studio").Paired).Kind);
        Assert.True(Device("device").Knows(studio.Key));
        studio.Remove(device.Key);
        Assert.Empty(Device("studio").Paired);
    }

    [Fact]
    public async Task Someone_in_the_middle_makes_the_codes_differ()
    {
        var (device, studio, attacker) = (Device("device"), Device("studio"), Device("attacker"));
        var (a, toDevice) = Pipe();
        var (b, toStudio) = Pipe();
        var left = Task.Run(() => new Pairing(Frames.Connect(a, device, true), device, DeviceKind.Phone));
        var right = Task.Run(() => new Pairing(Frames.Accept(b, studio, _ => Refusal.None), studio, DeviceKind.Studio));
        var (asStudio, asDevice) = Both(() => Frames.Accept(toDevice, attacker, _ => Refusal.None), () => Frames.Connect(toStudio, attacker, true));
        // Has to promise the device a number before it knows the one of the Studio.
        asStudio.Write(Pairing.Commitment(asStudio.Hash, Counting(0)));
        asDevice.Read();
        asDevice.Write(asStudio.Read());
        asStudio.Write(Counting(0));
        Assert.NotEqual((await left).Code, (await right).Code);
    }

    [Fact]
    public void A_number_other_than_the_promised_one_is_noticed()
    {
        var device = Device("device");
        var (a, b) = Pipe();
        var pairing = Task.Run(() => new Pairing(Frames.Connect(a, device, true), device, DeviceKind.Phone));
        var attacker = Frames.Accept(b, Device("attacker"), _ => Refusal.None);
        attacker.Write(Pairing.Commitment(attacker.Hash, Counting(0)));
        attacker.Read();
        attacker.Write(Counting(1));
        Assert.IsType<ProtocolException>(Assert.Throws<AggregateException>(() => pairing.Wait()).InnerException);
    }

    // Editing together

    static Furniture RandomFurniture(Random random, Furniture piece) => random.Next(4) switch
    {
        0 => piece with { Name = "Name " + random.Next(100) },
        1 => piece.Resize(new(1 + random.Next(20) / 10.0, 1, 1)),
        2 => piece with { Rotation = new(0, 1, 0, 0) },
        _ => piece with { Position = new(random.Next(50) / 10.0, 0.4, random.Next(40) / 10.0) },
    };

    static Edit? RandomEdit(Random random, Project project)
    {
        T? Any<T>(IReadOnlyList<T> parts) where T : class => parts.Count == 0 ? null : parts[random.Next(parts.Count)];
        var piece = Any(project.Furniture);
        var material = Any(project.Materials);
        var room = Any(project.Rooms);
        switch (random.Next(8))
        {
            case 0:
                return Edit.Of(Change.Add(Sample.Sofa with { Id = Part.NewId() }));
            case 1 when piece != null:
                return Edit.Of([.. project.Lights.Where(l => l.Furniture == piece.Id).Select(l => Change.Delete(l)), Change.Delete(piece)]);
            case 2 when room != null && material != null:
                return Edit.Of(Change.Replace(room, room with { FloorMaterial = material.Id }));
            case 3 when room != null:
                var paint = new Material { Id = Part.NewId(), Name = "Paint" };
                return Edit.Of(Change.Add(paint), Change.Replace(room, room with { CeilingMaterial = paint.Id }));
            case 4 when material != null && !project.Rooms.Any(r => r.Walls.Select(w => w.Material).Append(r.FloorMaterial).Append(r.CeilingMaterial).Contains(material.Id)):
                return Edit.Of(Change.Delete(material));
            case 5:
                return Edit.Of(Change.Replace(project.Daylight, project.Daylight with { North = random.Next(360) }));
            default:
                return piece == null ? null : Edit.Of(Change.Replace(piece, RandomFurniture(random, piece)));
        }
    }

    /// 3 devices and a Studio in one thread, with a clock that only moves when the test says so.
    sealed class World
    {
        sealed class Guest
        {
            public required string Key;
            public required Replica Replica;
            public Hub.Peer? Peer;
            public object Connection = new();
            public readonly Queue<(long At, byte[] Bytes)> Up = [];
            public readonly Queue<(long At, byte[] Bytes)> Down = [];
            public readonly HashSet<string> Holds = [];
        }

        readonly Random random;
        readonly List<Guest> guests = [];
        readonly HashSet<string> made = [];
        readonly HashSet<string> refused = [];
        readonly HashSet<string> accepted = [];
        readonly HashSet<string> safe = [];
        Project disk = Sample.Flat;
        long savedSeq;
        Hub hub;
        long now;

        public World(int seed)
        {
            random = new(seed);
            hub = NewHub();
            for (var i = 0; i < 3; i++)
                guests.Add(new() { Key = "device " + i, Replica = new(new() { Project = "invented" }, () => { }, new()) });
        }

        public int Overwritten { get; private set; }
        public int Refused => refused.Count;
        public int Made => made.Count;

        Hub NewHub()
        {
            var made = new Hub("invented", disk, () => now, () => { }, new());
            made.Receive(made.Connect("observer", m =>
            {
                if (m is not Edited { By: > 0 } e)
                    return;
                Assert.True(accepted.Add(e.Edit.Id), "An edit was taken twice.");
                Overwritten += e.Over ? 1 : 0;
            }), new Join());
            return made;
        }

        void Connect(Guest guest)
        {
            var connection = guest.Connection = new();
            void Send(Queue<(long At, byte[])> queue, object message)
            {
                if (guest.Connection == connection)
                    queue.Enqueue((Math.Max(queue.LastOrDefault().At, now + random.Next(400)), Wire.Encode(message)));
            }
            guest.Peer = hub.Connect(guest.Key, m => Send(guest.Down, m));
            // Open is the only message that does not go to the replica.
            var opened = (Open)Wire.Decode(guest.Down.Dequeue().Bytes);
            guest.Replica.Connect(opened.Log, m => Send(guest.Up, m));
        }

        void Disconnect(Guest guest)
        {
            if (guest.Peer == null)
                return;
            guest.Connection = new();
            hub.Disconnect(guest.Peer);
            guest.Replica.Disconnect();
            guest.Peer = null;
            guest.Up.Clear();
            guest.Down.Clear();
        }

        void Deliver()
        {
            foreach (var guest in guests)
            {
                while (guest.Peer != null && guest.Up.TryPeek(out var up) && up.At <= now)
                    hub.Receive(guest.Peer, Wire.Decode(guest.Up.Dequeue().Bytes));
                while (guest.Down.TryPeek(out var down) && down.At <= now)
                {
                    var message = Wire.Decode(guest.Down.Dequeue().Bytes);
                    if (message is Refused { Reason: RefusedFor.Invalid } no)
                        refused.Add(no.Id);
                    guest.Replica.Receive(message);
                }
            }
        }

        void Save()
        {
            var (project, seq) = hub.Snapshot();
            if (seq == savedSeq)
                return;
            savedSeq = seq;
            disk = Json.Read<Project>(Json.Write(project));
            safe.UnionWith(accepted);
            hub.Saved(seq);
        }

        void Crash()
        {
            guests.ForEach(Disconnect);
            accepted.Clear();
            savedSeq = 0;
            hub = NewHub();
        }

        void Act(SharedProject shared, HashSet<string> holds, bool isDevice)
        {
            if (random.Next(5) == 0 && shared.Project.Furniture.Count > 0)
            {
                var part = shared.Project.Furniture[random.Next(shared.Project.Furniture.Count)].Id;
                if (shared.Hold(part))
                    holds.Add(part);
            }
            foreach (var part in holds.ToArray())
            {
                shared.Drag(new() { Part = part, Position = new(random.NextDouble(), 0, 0) });
                if (random.Next(3) != 0)
                    continue;
                var piece = shared.Project.Furniture.FirstOrDefault(f => f.Id == part);
                if (piece != null)
                    Submit(Edit.Of(Change.Replace(piece, RandomFurniture(random, piece))));
                shared.Release(part);
                holds.Remove(part);
            }
            switch (random.Next(10))
            {
                case 0:
                    shared.Undo();
                    break;
                case 1:
                    shared.Redo();
                    break;
                default:
                    if (RandomEdit(random, shared.Project) is { } edit)
                        Submit(edit);
                    break;
            }

            void Submit(Edit edit)
            {
                if (shared.Edit(edit) && isDevice)
                    made.Add(edit.Id);
            }
        }

        public void Run(int steps)
        {
            var studioHolds = new HashSet<string>();
            for (var step = 0; step < steps; step++)
            {
                now += random.Next(150);
                var guest = guests[random.Next(guests.Count)];
                switch (random.Next(100))
                {
                    case < 4:
                        Disconnect(guest);
                        break;
                    case < 10:
                        if (guest.Peer == null)
                            Connect(guest);
                        break;
                    case 10:
                        // The app of the device starts again from its file.
                        Disconnect(guest);
                        guest.Holds.Clear();
                        guest.Replica = new(Json.Read<SyncState>(Json.Write(guest.Replica.Snapshot())), () => { }, new());
                        break;
                    case 11:
                        Crash();
                        studioHolds.Clear();
                        break;
                    case < 25:
                        Save();
                        break;
                    case < 35:
                        Act(hub, studioHolds, false);
                        break;
                    case < 60:
                        Act(guest.Replica, guest.Holds, true);
                        break;
                }
                hub.Tick();
                Deliver();
            }

            foreach (var guest in guests.Where(g => g.Peer == null))
                Connect(guest);
            foreach (var part in studioHolds)
                hub.Release(part);
            guests.ForEach(g => g.Holds.ToList().ForEach(g.Replica.Release));
            for (var i = 0; i < 20_000 && (i < 200 || guests.Any(g => g.Replica.Waiting > 0 || g.Up.Count + g.Down.Count > 0)); i++)
            {
                now += 100;
                hub.Tick();
                Deliver();
                Save();
            }

            Rules.Check(hub.Project);
            var valid = Json.Write(hub.Project);
            foreach (var guest in guests)
            {
                Assert.Equal(0, guest.Replica.Waiting);
                Assert.Equal(valid, Json.Write(guest.Replica.Project));
                Assert.Empty(guest.Replica.Held);
                Assert.Empty(guest.Replica.Moving);
            }
            Assert.Equal(valid, Json.Write(disk));
            Assert.Empty(made.Except(safe).Except(refused));
        }
    }

    [Fact]
    public void Random_edits_on_3_devices_always_end_with_the_same_valid_project()
    {
        var (made, refused, overwritten) = (0, 0, 0);
        var gate = new object();
        Parallel.For(0, 60, seed =>
        {
            var world = new World(seed);
            try
            {
                world.Run(400);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"Seed {seed}: {e.Message}", e);
            }
            lock (gate)
                (made, refused, overwritten) = (made + world.Made, refused + world.Refused, overwritten + world.Overwritten);
        });
        output.WriteLine($"{made} edits on devices, {refused} refused, {overwritten} replaced an unseen version");
        Assert.True(made > 1000 && refused > 10 && overwritten > 100);
    }

    /// Devices without delay. What the hub sends arrives before Receive returns.
    static (Hub Hub, Func<string, Replica> Join) Now(Func<long>? clock = null)
    {
        var hub = new Hub("invented", Sample.Flat, clock ?? (() => 0), () => { }, new());
        return (hub, key =>
        {
            var replica = new Replica(new() { Project = "invented" }, () => { }, new());
            Join(hub, key, replica);
            return replica;
        }
        );
    }

    static Hub.Peer Join(Hub hub, string key, Replica replica)
    {
        var up = new Queue<object>();
        var down = new Queue<object>();
        var busy = false;
        Hub.Peer? peer = null;
        peer = hub.Connect(key, m => { down.Enqueue(m); Flow(); });
        replica.Connect(((Open)down.Dequeue()).Log, m => { up.Enqueue(m); Flow(); });
        Flow();
        return peer;

        void Flow()
        {
            if (busy || peer == null)
                return;
            busy = true;
            while (up.Count + down.Count > 0)
                if (down.TryDequeue(out var toDevice))
                    replica.Receive(toDevice);
                else
                    hub.Receive(peer, up.Dequeue());
            busy = false;
        }
    }

    static Edit Rename(Project project, string id, string name)
    {
        var piece = project.Furniture.Single(f => f.Id == id);
        return Edit.Of(Change.Replace(piece, piece with { Name = name }));
    }

    static string NameOf(SharedProject shared, string id) => shared.Project.Furniture.Single(f => f.Id == id).Name;

    [Fact]
    public void An_overwritten_version_is_reported_and_undo_brings_it_back()
    {
        var notices = new Notices();
        var (hub, _) = Now();
        var away = new Replica(new() { Project = "invented", State = Sample.Flat, Seq = 0, Log = "earlier" }, () => { }, notices);
        Assert.True(away.Edit(Rename(away.Project, "sofa", "From the device")));
        Assert.True(hub.Edit(Rename(hub.Project, "sofa", "From the Studio")));

        Join(hub, "device", away);
        Assert.Equal("From the device", NameOf(hub, "sofa"));
        Assert.True(notices.TryTake(out var notice));
        Assert.Equal(NoticeKind.Overwritten, notice.Kind);
        Assert.Equal("From the Studio", ((Furniture)notice.Edit!.Changes[0].Before!).Name);

        Assert.True(away.Undo());
        Assert.Equal("From the Studio", NameOf(hub, "sofa"));
        Assert.True(away.Redo());
        Assert.Equal("From the device", NameOf(hub, "sofa"));
    }

    [Fact]
    public void A_held_piece_is_locked_until_it_is_released_or_forgotten()
    {
        var now = 0L;
        var (hub, join) = Now(() => now);
        var (a, b) = (join("a"), join("b"));
        Assert.True(a.Hold("sofa"));
        Assert.False(b.Hold("sofa"));
        Assert.False(hub.Hold("sofa"));
        Assert.False(b.Edit(Rename(b.Project, "sofa", "B")));
        a.Drag(new() { Part = "sofa", Position = new(9, 9, 9) });
        Assert.Equal(9, b.Moving["sofa"].Position.X);
        Assert.Equal(9, hub.Moving["sofa"].Position.X);
        Assert.Empty(a.Moving);
        Assert.Equal(Json.Write(Sample.Flat), Json.Write(b.Project));

        Assert.True(a.Edit(Rename(a.Project, "sofa", "A")));
        a.Release("sofa");
        Assert.Empty(b.Held);
        Assert.Empty(b.Moving);
        Assert.True(b.Hold("sofa"));
        now += Hub.HoldMilliseconds + 1;
        hub.Tick();
        Assert.Empty(a.Held);
        Assert.True(a.Edit(Rename(a.Project, "sofa", "Again")));
        Assert.Equal("Again", NameOf(b, "sofa"));
    }

    [Fact]
    public void An_edit_of_a_held_piece_waits_and_a_lost_connection_frees_the_piece()
    {
        var (hub, _) = Now();
        var (a, b) = (new Replica(new() { Project = "invented", State = Sample.Flat }, () => { }, new()), new Replica(new() { Project = "invented" }, () => { }, new()));
        Assert.True(a.Edit(Rename(a.Project, "sofa", "Offline")));
        Assert.True(a.Edit(Rename(a.Project, "bed", "Later")));
        var peer = Join(hub, "b", b);
        Assert.True(b.Hold("sofa"));
        Join(hub, "a", a);
        Assert.Equal(2, a.Waiting);
        Assert.Equal("Sofa", NameOf(hub, "sofa"));
        hub.Disconnect(peer);
        Assert.Equal("Offline", NameOf(hub, "sofa"));
        Assert.Equal("Later", NameOf(hub, "bed"));
    }

    [Fact]
    public void What_a_device_sends_never_breaks_the_project()
    {
        var (hub, _) = Now();
        var answers = new List<object>();
        var peer = hub.Connect("device", answers.Add);
        Assert.Throws<ProtocolException>(() => hub.Receive(peer, new Hold { Part = "sofa" }));
        hub.Receive(peer, new Join());
        answers.Clear();
        var before = Json.Write(hub.Project);
        foreach (var json in new[]
        {
            """{ "id": "e", "changes": [{ "kind": "daylight", "before": { "id": "daylight" } }] }""",
            """{ "id": "e", "changes": [{ "kind": "light", "after": { "id": "sofa" } }] }""",
            """{ "id": "e", "changes": [{ "kind": "room", "after": { "id": "r", "height": 2, "floor": [[0, 0], [1, 0], [1, 1]], "walls": [null] } }] }""",
            """{ "id": "e", "changes": [{ "kind": "furniture", "after": { "id": "x", "model": "../../x.glb", "size": [1, 1, 1], "originalSize": [1, 1, 1] } }] }""",
        })
            hub.Receive(peer, Wire.Decode([4, .. Encoding.UTF8.GetBytes(json)]));
        Assert.Equal(4, answers.OfType<Refused>().Count(r => r.Reason == RefusedFor.Invalid));
        Assert.Equal(4, answers.Count);
        Assert.Throws<FormatException>(() => hub.Edit(Rename(hub.Project, "sofa", "\ud800")));
        Assert.Throws<ProtocolException>(() => hub.Receive(peer, new Edit { Id = "../e" }));
        Assert.Throws<ProtocolException>(() => hub.Receive(peer, new Drag { Part = "sofa", Position = new(double.NaN, 0, 0) }));
        for (var i = 0; i < 1000; i++)
            hub.Receive(peer, new Hold { Part = "nothing-" + i });
        Assert.Empty(hub.Held);
        var large = Sample.Sofa with { Name = new string('x', 3 << 20) };
        for (var i = 0; i < 15; i++)
            hub.Receive(peer, new Edit { Changes = [Change.Add(large with { Id = "large-" + i })] });
        Assert.True(Json.Write(hub.Project).Length < Hub.MostBytes);
        Assert.Contains(answers, a => a is Refused);
        Assert.NotEqual(before, Json.Write(hub.Project));

        foreach (var bytes in new byte[][] { [], [0], [99], [2], [2, (byte)'{'], [4, 0xFF], [16, 1, 2], [2, .. Bytes.Ascii("""{ "unknown": 1 }""")], [4, .. Bytes.Ascii("""{ "changes": [null] }""")], [2, .. Bytes.Ascii(new string('[', 100_000))] })
            Assert.Throws<ProtocolException>(() => Wire.Decode(bytes));
    }

    // Files

    /// 2 ends of a file transfer in one thread. Cut says after how many answers the connection breaks.
    sealed class Wires : IDisposable
    {
        readonly Queue<object> toStudio = [];
        readonly Queue<object> toDevice = [];
        readonly Transfer studio;
        readonly Transfer device;
        public readonly Notices Notices = new();
        public long Bytes;
        public long Now;
        public Func<Data, Data> Change = d => d;

        public Wires(ProjectFolder studioFolder, ProjectFolder deviceFolder, params string[] scans)
        {
            var outgoing = new ConcurrentDictionary<string, Outgoing>(scans.Select(s => new Outgoing(s)).ToDictionary(o => o.Offer.Id));
            studio = new(studioFolder, new(), new ConcurrentDictionary<string, Outgoing>(), toDevice.Enqueue, () => Now, Notices);
            device = new(deviceFolder, new(), outgoing, toStudio.Enqueue, () => Now, new());
            foreach (var scan in outgoing.Values)
                studio.Receive(scan.Offer);
        }

        public ScanResult? Result { get; private set; }
        public int Waits { get; private set; }

        public void Run(string[]? missing = null, int cut = int.MaxValue)
        {
            studio.Tick(missing ?? []);
            while (toStudio.Count + toDevice.Count > 0 && cut > 0)
            {
                while (toDevice.TryDequeue(out var message))
                    if (message is ScanResult result)
                        Result = result;
                    else if (message is ScanWaits)
                        Waits++;
                    else
                        device.Receive(message);
                if (!toStudio.TryDequeue(out var answer))
                    continue;
                if (answer is Data data)
                {
                    Bytes += data.Content.Length;
                    answer = Change(data);
                }
                studio.Receive(answer);
                cut--;
            }
        }

        public void Dispose()
        {
            studio.Dispose();
            device.Dispose();
        }
    }

    static byte[] Noise(int count, int seed = 1)
    {
        var bytes = new byte[count];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// An invented scan with this many bytes of mesh.
    string WriteScan(int mesh)
    {
        var folder = Path.Combine(dir, "phone-scan");
        Directory.CreateDirectory(Path.Combine(folder, "photos"));
        Directory.CreateDirectory(Path.Combine(folder, "depth"));
        File.WriteAllBytes(Path.Combine(folder, "mesh.ply"), Noise(mesh));
        File.WriteAllBytes(Path.Combine(folder, "photos/0001.jpg"), Noise(200_000, 2));
        File.WriteAllBytes(Path.Combine(folder, "depth/0001.png"), Noise(1, 3));
        ProjectFolder.WriteScan(folder, Sample.Scan);
        return folder;
    }

    (ProjectFolder Studio, ProjectFolder Device) Folders() =>
        (new(Path.Combine(dir, "studio")), new(Path.Combine(dir, "device")));

    static void AssertSame(string a, string b)
    {
        var files = Directory.GetFiles(a, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(a, f)).Order().ToArray();
        Assert.Equal(files, Directory.GetFiles(b, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(b, f)).Order());
        foreach (var file in files)
            Assert.True(File.ReadAllBytes(Path.Combine(a, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(b, file))), file);
    }

    [Fact]
    public void An_interrupted_scan_goes_on_and_only_shows_when_it_is_complete()
    {
        var (studio, device) = Folders();
        var scan = WriteScan(1_000_000);
        var arrived = studio.ScanFolder("flat");
        var bytes = 0L;
        var tries = 0;
        for (; !Directory.Exists(arrived); tries++)
        {
            Assert.True(tries < 100);
            using var wires = new Wires(studio, device, scan);
            wires.Run(cut: 3);
            bytes += wires.Bytes;
            if (Directory.Exists(arrived))
                Assert.True(wires.Result!.Ok);
        }
        Assert.InRange(tries, 5, 20);
        AssertSame(scan, arrived);
        // Nothing arrives twice.
        Assert.Equal(new DirectoryInfo(scan).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length), bytes);
        Assert.Single(Directory.GetDirectories(Path.Combine(studio.Path, "scans")));

        using var again = new Wires(studio, device, scan);
        again.Run();
        Assert.True(again.Result!.Ok);
        Assert.Equal(0, again.Bytes);
    }

    [Fact]
    public void Photos_without_a_place_arrive_as_they_are()
    {
        var (studio, device) = Folders();
        var photos = Path.Combine(dir, "photos-only");
        Directory.CreateDirectory(Path.Combine(photos, "photos"));
        for (var i = 0; i < 30; i++)
            File.WriteAllBytes(Path.Combine(photos, "photos", $"{i:0000}.jpg"), Noise(100_000, i));
        ProjectFolder.WritePhotos(photos, "loose");
        var arrived = studio.ScanFolder("loose");
        for (var tries = 0; !Directory.Exists(arrived); tries++)
        {
            Assert.True(tries < 100);
            using var wires = new Wires(studio, device, photos);
            wires.Run(cut: 5);
        }
        AssertSame(photos, arrived);
        Assert.Equal(30, studio.LoadScan("loose").Loose!.Count);

        File.WriteAllBytes(Path.Combine(photos, "photos", "a photo.jpg"), Noise(1, 1));
        Assert.Throws<FormatException>(() => ProjectFolder.WritePhotos(photos, "loose"));
    }

    /// The phone may delete a scan that has arrived.
    [Fact]
    public void Another_scan_with_a_taken_id_has_not_arrived()
    {
        var (studio, device) = Folders();
        var scan = WriteScan(100_000);
        using (var wires = new Wires(studio, device, scan))
            wires.Run();
        var there = File.ReadAllText(Path.Combine(studio.ScanFolder("flat"), "scan.json"));

        File.AppendAllText(Path.Combine(scan, "scan.json"), "\n");
        using var other = new Wires(studio, device, scan);
        other.Run();
        Assert.False(other.Result!.Ok);
        Assert.Equal(there, File.ReadAllText(Path.Combine(studio.ScanFolder("flat"), "scan.json")));
    }

    [Fact]
    public void An_interrupted_asset_goes_on_and_a_wrong_one_is_never_used()
    {
        var (studio, device) = Folders();
        var name = device.AddAsset(new MemoryStream(Noise(500_000)), "glb");
        using (var wires = new Wires(studio, device))
        {
            wires.Run([name], 3);
            Assert.False(File.Exists(studio.Asset(name)));
        }
        using (var wires = new Wires(studio, device))
        {
            wires.Run([name]);
            Assert.Equal(500_000 - 3 * Transfer.Piece, wires.Bytes);
            Assert.Equal(File.ReadAllBytes(device.Asset(name)), File.ReadAllBytes(studio.Asset(name)));
        }

        File.Delete(studio.Asset(name));
        using (var wires = new Wires(studio, device) { Change = d => d with { Content = [.. d.Content.Select(b => (byte)(b ^ 1))] } })
        {
            wires.Run([name]);
            Assert.Empty(Directory.GetFiles(Path.Combine(studio.Path, "assets")));
        }

        // Half of the file is wrong, for example after a crash. The whole file is fetched again.
        File.WriteAllBytes(studio.Asset(name) + ".part", new byte[100_000]);
        using (var wires = new Wires(studio, device))
        {
            wires.Run([name]);
            Assert.True(File.Exists(studio.Asset(name)));
        }
    }

    [Fact]
    public void A_scan_that_is_not_what_it_says_is_refused()
    {
        var (studio, device) = Folders();
        var scan = WriteScan(100_000);
        using (var wires = new Wires(studio, device, scan) { Change = d => d with { Content = new byte[d.Content.Length] } })
        {
            wires.Run();
            Assert.False(wires.Result!.Ok);
            Assert.Equal(ScanProblem.Damaged, wires.Result.Reason);
        }
        Assert.Empty(Directory.GetDirectories(Path.Combine(studio.Path, "scans")));

        var good = new Outgoing(scan).Offer;
        var file = good.Files[0];
        foreach (var bad in new[]
        {
            good with { Id = "../../x" },
            good with { Files = [.. good.Files, file with { Name = "../evil.jpg" }] },
            good with { Files = [.. good.Files, file with { Name = "photos/../../x.jpg" }] },
            good with { Files = [.. good.Files, file with { Name = "photos/x.exe" }] },
            good with { Files = [.. good.Files, file] },
            good with { Files = [.. good.Files.Skip(1), file with { Size = -1 }] },
            good with { Files = [.. good.Files.Skip(1), file with { Size = 5L << 30 }] },
            good with { Files = [file] },
        })
        {
            var answers = new List<object>();
            using var transfer = new Transfer(studio, new(), new ConcurrentDictionary<string, Outgoing>(), answers.Add, () => 0, new());
            transfer.Receive(bad);
            Assert.Equal((false, ScanProblem.Unfit), (Assert.IsType<ScanResult>(Assert.Single(answers)).Ok, ((ScanResult)answers[0]).Reason));
        }
        Assert.Empty(Directory.GetFiles(dir, "*evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Only_assets_and_offered_scans_can_be_asked_for()
    {
        var (studio, device) = Folders();
        ProjectFolder.Create(device.Path, Sample.Flat);
        var answers = new List<object>();
        using var transfer = new Transfer(device, new(), new ConcurrentDictionary<string, Outgoing>(), answers.Add, () => 0, new());
        foreach (var name in new[] { "../project.json", "project.json", "/etc/passwd", new string('0', 64) + ".glb" })
            transfer.Receive(new Get { Name = name, Count = 10 });
        transfer.Receive(new Get { Scan = "flat", Name = "scan.json", Count = 10 });
        Assert.Equal(5, answers.OfType<Missing>().Count());
        Assert.Throws<ProtocolException>(() => transfer.Receive(new Get { Count = Transfer.Piece + 1 }));
        Assert.Throws<ProtocolException>(() => transfer.Receive(new Data()));
        Assert.Throws<ProtocolException>(() => transfer.Receive(new Missing()));
    }

    [Fact]
    public void A_disk_that_cannot_be_written_stops_a_transfer_until_it_can()
    {
        var (studio, device) = Folders();
        var scan = WriteScan(100_000);
        Directory.CreateDirectory(studio.Path);
        // A file where the folder should be fails on every system.
        File.WriteAllText(Path.Combine(studio.Path, "scans"), "");
        using var wires = new Wires(studio, device, scan);
        wires.Run();
        Assert.True(wires.Notices.TryTake(out var notice));
        Assert.Equal(NoticeKind.StorageFailed, notice.Kind);
        Assert.Null(wires.Result);
        // The phone can say it as well.
        Assert.Equal(1, wires.Waits);
        File.Delete(Path.Combine(studio.Path, "scans"));
        wires.Now = 20_000;
        wires.Run();
        Assert.True(wires.Result!.Ok);
        AssertSame(scan, studio.ScanFolder("flat"));
    }

    // Finding

    [Fact]
    public void A_studio_is_found_by_its_service_and_says_no_name()
    {
        var address = IPAddress.Parse("192.0.2.1");
        Assert.True(Dns.AsksFor(Dns.Query(), "vistara-00"));
        Assert.Equal(1234, Dns.ReadPort(Dns.Answer("vistara-00", address, 1234)));
        Assert.Equal(1234, Dns.ReadPort(Dns.AnswerDirectly(Dns.Query(), "vistara-00", address, 1234)));
        Assert.Null(Dns.ReadPort(Dns.Query()));
        Assert.False(Dns.AsksFor(Dns.Answer("vistara-00", address, 1234), "vistara-00"));
        var text = Encoding.ASCII.GetString(Dns.Answer("vistara-00", address, 1234));
        Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);

        var random = new Random(1);
        foreach (var good in new[] { Dns.Query(), Dns.Answer("vistara-00", address, 1234) })
            for (var i = 0; i < 20_000; i++)
            {
                var bad = good[..random.Next(good.Length + 1)];
                for (var n = random.Next(4); n > 0 && bad.Length > 0; n--)
                    bad[random.Next(bad.Length)] = (byte)random.Next(256);
                Dns.AsksFor(bad, "vistara-00");
                Dns.ReadPort(bad);
            }
        // A name that points at itself.
        Assert.False(Dns.AsksFor([0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12, 0, 12, 0, 1], "vistara-00"));
    }

    // Real sockets

    (StudioServer Server, ProjectFolder Folder, Identity Identity) StartStudio()
    {
        var path = Path.Combine(dir, "studio");
        var folder = File.Exists(Path.Combine(path, "project.json")) ? new ProjectFolder(path) : ProjectFolder.Create(path, Sample.Flat);
        var identity = Device("studio");
        return (Keep(new StudioServer(folder, identity, 0, false)), folder, identity);
    }

    Identity PairOver(StudioServer server, string name)
    {
        var device = Device(name);
        server.OpenPairing();
        using var pairing = Pairing.Connect("127.0.0.1", server.Port, device, DeviceKind.Headset);
        Until(() => server.Pairing != null, "the code in the Studio");
        Assert.Equal(pairing.Code, server.Pairing!.Code);
        pairing.Answer(true);
        server.Pairing.Answer(true);
        Until(() => pairing.State == PairingState.Paired && server.Pairing.State == PairingState.Paired, "the pairing");
        return device;
    }

    StudioLink Link(StudioServer server, Identity device, string name, int? port = null) =>
        Keep(new StudioLink(Path.Combine(dir, "copies", name), device, "127.0.0.1:" + (port ?? server.Port)));

    /// A slow network: passes on one connection with this many bytes per second in each direction.
    int SlowRoadTo(int port, int bytesPerSecond)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task.Run(() =>
        {
            var near = Keep(listener.AcceptTcpClient());
            listener.Dispose();
            var far = Keep(new TcpClient("127.0.0.1", port));
            foreach (var (from, to) in new[] { (near, far), (far, near) })
            {
                from.NoDelay = true;
                new Thread(() =>
                {
                    var buffer = new byte[16 * 1024];
                    var free = Stopwatch.StartNew();
                    var next = 0.0;
                    try
                    {
                        for (int read; (read = from.GetStream().Read(buffer)) > 0;)
                        {
                            next = Math.Max(next, free.Elapsed.TotalSeconds) + (double)read / bytesPerSecond;
                            Thread.Sleep(TimeSpan.FromSeconds(Math.Max(0, next - free.Elapsed.TotalSeconds)));
                            to.GetStream().Write(buffer, 0, read);
                        }
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
                    {
                    }
                })
                { IsBackground = true }.Start();
            }
        });
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    static void UntilJoined(StudioLink link) => Until(() => link.Shared != null, "the project");

    [Fact]
    public void Only_a_paired_device_gets_in()
    {
        var (server, _, studio) = StartStudio();
        var stranger = Device("stranger");
        Assert.Equal(Refusal.PairingClosed, Assert.Throws<RefusedException>(() => Pairing.Connect("127.0.0.1", server.Port, stranger, DeviceKind.Phone)).Reason);

        // Knows the key of the Studio, but the Studio does not know this device.
        stranger.Add(studio.Key, DeviceKind.Studio);
        var refused = Link(server, stranger, "stranger");
        Until(() => refused.State == LinkState.NotPaired, "the refusal");
        Assert.Null(refused.Shared);

        // Looks like the Studio, but has another key. The device leaves without saying who it is.
        var (a, b) = Pipe();
        var fake = Task.Run(() => Frames.Accept(b, Device("fake"), _ => Refusal.None));
        Assert.Throws<StrangerException>(() => Frames.Connect(a, stranger, false));
        a.Dispose();
        Assert.Throws<AggregateException>(() => fake.Wait());

        var link = Link(server, PairOver(server, "device"), "device");
        UntilJoined(link);
        server.Remove(Assert.Single(server.Connected).Key);
        Until(() => link.State == LinkState.NotPaired, "the removal");
        Assert.Empty(server.Connected);
    }

    [Fact]
    public void Silent_and_noisy_strangers_do_not_keep_a_paired_device_out()
    {
        var (server, _, _) = StartStudio();
        var device = PairOver(server, "device");
        var strangers = Enumerable.Range(0, 60).Select(i =>
        {
            var client = Keep(new TcpClient());
            client.Connect(IPAddress.Loopback, server.Port);
            if (i % 2 == 0)
                client.GetStream().Write(Noise(i * 100));
            return client;
        }).ToArray();
        var link = Link(server, device, "device");
        UntilJoined(link);

        // A paired device that sends a message without end, one that is too large, and one that never reads.
        var bad = Task.Run(() =>
        {
            using var client = new TcpClient("127.0.0.1", server.Port);
            var frames = Frames.Connect(client.GetStream(), PairedStranger(server), false);
            var frame = new byte[Frames.MostPlain];
            frame[0] = 1;
            for (var i = 0; i < 200; i++)
                frames.Write(frame);
        });
        Assert.IsAssignableFrom<IOException>(Assert.Throws<AggregateException>(() => bad.Wait(20_000)).InnerException);
        Assert.True(link.Shared!.Edit(Rename(link.Shared.Project, "sofa", "Still here")));
        Until(() => NameOf(server.Shared, "sofa") == "Still here", "the edit");
    }

    Identity PairedStranger(StudioServer server) => PairOver(server, "bad");

    [Fact]
    public void Edits_made_offline_arrive_after_both_have_restarted()
    {
        var (server, folder, _) = StartStudio();
        var device = PairOver(server, "device");
        var link = Link(server, device, "device");
        UntilJoined(link);
        server.Dispose();
        Until(() => link.State == LinkState.Searching, "the end of the Studio");

        var model = link.Folder!.AddAsset(new MemoryStream(Noise(300_000)), "glb");
        var sofa = link.Shared!.Project.Furniture[0];
        Assert.True(link.Shared.Edit(Edit.Of(Change.Replace(sofa, sofa with { Model = model, Name = "Offline" }))));
        Assert.Equal(1, link.Waiting);
        link.Dispose();

        (server, _, _) = StartStudio();
        link = Link(server, device, "device");
        Assert.Equal("Offline", link.Shared!.Project.Furniture[0].Name);
        Until(() => link.Waiting == 0, "the saving");
        Assert.Equal("Offline", folder.Load().Furniture[0].Name);
        Until(() => File.Exists(folder.Asset(model)), "the model");

        // And on to the next device, which has the edit before it has the model.
        var other = Link(server, PairOver(server, "other"), "other");
        UntilJoined(other);
        Until(() => File.Exists(other.Folder!.Asset(model)), "the model on the other device");
        Assert.Equal(File.ReadAllBytes(folder.Asset(model)), File.ReadAllBytes(other.Folder!.Asset(model)));
    }

    [Theory]
    [InlineData(200, null)]
    [InlineData(10, 4_000_000)]
    public void Edits_arrive_quickly_also_while_a_large_scan_is_sent(int megabytes, int? bytesPerSecond)
    {
        var (server, folder, _) = StartStudio();
        var a = Link(server, PairOver(server, "a"), "a", bytesPerSecond == null ? null : SlowRoadTo(server.Port, bytesPerSecond.Value));
        var b = Link(server, PairOver(server, "b"), "b");
        UntilJoined(a);
        UntilJoined(b);

        List<double> Measure(Func<int, bool> goOn)
        {
            var times = new List<double>();
            for (var i = 0; goOn(i); i++)
            {
                // From the sending device over the Studio to the other device, and from the Studio to the sending device.
                var (from, to) = i % 2 == 0 ? (a.Shared!, b.Shared!) : (server.Shared, a.Shared!);
                var name = $"{i} {times.Count}";
                var time = Stopwatch.StartNew();
                Assert.True(from.Edit(Rename(from.Project, "sofa", name)));
                while (NameOf(to, "sofa") != name)
                {
                    Assert.True(time.Elapsed.TotalSeconds < 10);
                    Thread.Yield();
                }
                times.Add(time.Elapsed.TotalMilliseconds);
                Until(() => NameOf(a.Shared!, "sofa") == name, "the edit everywhere");
            }
            times.Sort();
            return times;
        }

        Measure(i => i < 20);
        var idle = Measure(i => i < 100);
        var scan = WriteScan(megabytes << 20);
        a.SendScan(scan);
        var clock = Stopwatch.StartNew();
        var arrived = false;
        var busy = Measure(_ => !arrived && !(arrived = File.Exists(Path.Combine(folder.ScanFolder("flat"), "scan.json"))));
        var seconds = clock.Elapsed.TotalSeconds;
        AssertSame(scan, folder.ScanFolder("flat"));
        foreach (var (name, times) in new[] { ("idle", idle), ($"during a {megabytes} MB scan", busy) })
            output.WriteLine($"{name}: {times.Count} edits, median {times[times.Count / 2]:0.0} ms, 95 % under {times[times.Count * 95 / 100]:0.0} ms, slowest {times[^1]:0.0} ms");
        output.WriteLine($"{megabytes} MB in {seconds:0.0} s, limit {bytesPerSecond}");
        Assert.True(busy.Count > 10);
        Assert.InRange(busy[busy.Count * 95 / 100], 0, 200);
    }
}
