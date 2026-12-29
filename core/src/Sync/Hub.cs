using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core.Sync
{
    /// The project in the Studio: puts the edits of all devices in one order and says who holds what.
    /// No sockets, no threads and no clock of its own, so a test can play any order of events.
    sealed class Hub : SharedProject
    {
        /// Of the project as JSON. A device keeps all of it in memory.
        public const int MostBytes = 32 << 20;
        /// A held part without a sign of life for this long is free again.
        public const int HoldMilliseconds = 10_000;
        const int MostHeld = 256;
        const int MostLogged = 2000;
        const int MostLoggedBytes = 8 << 20;

        /// A connected device.
        public sealed class Peer
        {
            internal Peer(int number, Action<object> send) => (Number, Send) = (number, send);
            public int Number { get; }
            internal Action<object> Send { get; }
            internal bool Joined { get; set; }
        }

        readonly string id;
        readonly string log = Part.NewId();
        readonly Func<long> clock;
        readonly Action changed;
        readonly Dictionary<string, int> numbers = new Dictionary<string, int>();
        readonly Dictionary<int, Peer> peers = new Dictionary<int, Peer>();
        readonly Dictionary<int, string> last = new Dictionary<int, string>();
        readonly Dictionary<string, long> seen = new Dictionary<string, long>();
        readonly Queue<(Edited Edited, long Bytes)> logged = new Queue<(Edited, long)>();
        long loggedBytes;
        long bytes;
        long seq;
        long saved;

        /// Changed is called for every new state that needs saving. It must return at once.
        public Hub(string id, Project project, Func<long> clock, Action changed, Notices notices) : base(project, notices)
        {
            Rules.Check(project);
            (this.id, this.clock, this.changed) = (id, clock, changed);
            bytes = SizeOf(project);
            if (bytes > MostBytes)
                throw new FormatException("The project is too large.");
        }

        /// The state to save, and what to tell Saved afterwards.
        public (Project Project, long Seq) Snapshot()
        {
            lock (Gate)
                return (Project, seq);
        }

        public void Saved(long upTo)
        {
            lock (Gate)
            {
                if (upTo <= saved)
                    return;
                saved = upTo;
                Broadcast(new Saved { Seq = saved });
            }
        }

        /// Send must not block. It may be called from any thread.
        public Peer Connect(string key, Action<object> send)
        {
            lock (Gate)
            {
                if (!numbers.TryGetValue(key, out var number))
                    numbers[key] = number = numbers.Count + 1;
                if (peers.TryGetValue(number, out var old))
                    Disconnect(old);
                send(new Open { Project = id, Log = log });
                return peers[number] = new Peer(number, send);
            }
        }

        public void Disconnect(Peer peer)
        {
            lock (Gate)
            {
                if (!peers.TryGetValue(peer.Number, out var current) || current != peer)
                    return;
                peers.Remove(peer.Number);
                Free(part => Held[part] == peer.Number);
            }
        }

        public void Tick()
        {
            lock (Gate)
                Free(part => clock() - seen[part] > HoldMilliseconds);
        }

        public void Receive(Peer peer, object message)
        {
            lock (Gate)
            {
                if (!peers.TryGetValue(peer.Number, out var current) || current != peer)
                    return;
                if (message is Join join)
                {
                    Welcome(peer, join);
                    return;
                }
                if (!peer.Joined)
                    throw new ProtocolException("The device has not joined.");
                switch (message)
                {
                    case Edit edit:
                        Take(peer, edit);
                        break;
                    case Hold hold:
                        if (!Hold(peer.Number, hold.Part))
                            peer.Send(new Held { Parts = new Dictionary<string, int>(Held) });
                        break;
                    case Drag drag:
                        if (!drag.IsValid)
                            throw new ProtocolException("A position is not valid.");
                        Show(drag with { By = peer.Number });
                        break;
                    case Release release:
                        Free(part => part == release.Part && Held[part] == peer.Number);
                        break;
                    default:
                        throw new ProtocolException("Not a message for the Studio.");
                }
            }
        }

        public override bool Hold(string part)
        {
            lock (Gate)
                return Hold(0, part);
        }

        public override void Drag(Drag drag)
        {
            lock (Gate)
                Show(drag with { By = 0 });
        }

        public override void Release(string part)
        {
            lock (Gate)
                Free(p => p == part && Held[p] == 0);
        }

        private protected override Edit Submit(Edit edit) => Accept(0, edit).Edit;

        void Welcome(Peer peer, Join join)
        {
            var behind = join.Log == log && join.Seq <= seq ? seq - join.Seq : long.MaxValue;
            var catchesUp = behind <= logged.Count;
            peer.Joined = true;
            peer.Send(new Welcome
            {
                You = peer.Number,
                Seq = catchesUp ? join.Seq : seq,
                Saved = saved,
                Last = last.TryGetValue(peer.Number, out var id) ? id : null,
                Project = catchesUp ? null : Project,
            });
            if (catchesUp)
                foreach (var (edited, _) in logged.Skip(logged.Count - (int)behind))
                    peer.Send(edited);
            peer.Send(new Held { Parts = new Dictionary<string, int>(Held) });
            foreach (var drag in Moving.Values)
                peer.Send(drag);
        }

        void Take(Peer peer, Edit edit)
        {
            if (!Rules.IsId(edit.Id))
                throw new ProtocolException("An edit has no valid id.");
            if (edit.Changes.Any(c => c != null && Held.TryGetValue(c.Either.Id, out var by) && by != peer.Number))
            {
                peer.Send(new Refused { Id = edit.Id, Reason = RefusedFor.Held });
                return;
            }
            try
            {
                Accept(peer.Number, edit);
            }
            // What a device sends can be wrong in every way. Nothing has changed yet when this happens.
            catch (Exception e) when (e is FormatException || e is NullReferenceException || e is ArgumentException)
            {
                peer.Send(new Refused { Id = edit.Id, Reason = RefusedFor.Invalid });
            }
        }

        Edited Accept(int by, Edit edit)
        {
            var parts = Rules.Parts(Project).ToDictionary(p => p.Id);
            var changes = new List<Change>();
            var over = false;
            var size = bytes;
            foreach (var change in edit.Changes)
            {
                var part = change.Either.Id;
                parts.TryGetValue(part, out var now);
                // Someone else has deleted it already.
                if (now == null && change.After == null)
                    continue;
                over |= !Editing.Same(now, change.Before) && !Editing.Same(now, change.After);
                changes.Add(Change.Between(now, change.After));
                size += SizeOf(change.After) - SizeOf(now);
                if (change.After == null)
                    parts.Remove(part);
                else
                    parts[part] = change.After;
            }
            if (size > MostBytes)
                throw new FormatException("The project is too large.");
            var real = edit with { Changes = changes };
            Project = Project.Apply(real);

            bytes = size;
            last[by] = edit.Id;
            var edited = new Edited { Seq = ++seq, By = by, Over = over, Edit = real };
            var length = changes.Sum(c => SizeOf(c.Before) + SizeOf(c.After));
            logged.Enqueue((edited, length));
            loggedBytes += length;
            while (logged.Count > MostLogged || loggedBytes > MostLoggedBytes)
                loggedBytes -= logged.Dequeue().Bytes;

            Broadcast(edited);
            Moving = Without(Moving, part => changes.Any(c => c.Either.Id == part));
            if (over)
                Notices.Add(new Notice(NoticeKind.Overwritten, Edit: real));
            changed();
            return edited;
        }

        static long SizeOf(object? value) => value == null ? 0 : Wire.SizeOf(value);

        bool Hold(int by, string part)
        {
            if (Held.TryGetValue(part, out var holder))
            {
                if (holder == by)
                    seen[part] = clock();
                return holder == by;
            }
            // A piece that is not there cannot be held, or a device could fill the memory with names.
            if (Rules.Parts(Project).Any(p => p.Id == part) && Held.Values.Count(b => b == by) < MostHeld)
            {
                seen[part] = clock();
                Held = With(Held, part, by);
                Broadcast(new Held { Parts = new Dictionary<string, int>(Held) });
            }
            return true;
        }

        void Show(Drag drag)
        {
            // Also takes the piece again after its hold has run out.
            if (!Hold(drag.By, drag.Part) || !Held.ContainsKey(drag.Part))
                return;
            if (drag.By != 0)
                Moving = With(Moving, drag.Part, drag);
            Broadcast(drag, drag.By);
        }

        void Free(Func<string, bool> which)
        {
            var left = Without(Held, which);
            if (left == Held)
                return;
            foreach (var part in Held.Keys.Where(which).ToArray())
                seen.Remove(part);
            Held = left;
            Moving = Without(Moving, part => !left.ContainsKey(part));
            Broadcast(new Held { Parts = new Dictionary<string, int>(Held) });
        }

        void Broadcast(object message, int except = -1)
        {
            foreach (var peer in peers.Values)
                if (peer.Joined && peer.Number != except)
                    peer.Send(message);
        }
    }
}
