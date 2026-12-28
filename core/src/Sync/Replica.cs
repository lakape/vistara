using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core.Sync
{
    /// sync.json in a project folder. The Studio only has the id in it, because project.json has the state.
    /// Another device has everything here: the last state of the Studio, and the own edits that may not be on its disk.
    sealed record SyncState
    {
        public const string File = "sync.json";

        /// Random, the same on every device.
        public string Project { get; init; } = "";
        public string Log { get; init; } = "";
        public long Seq { get; init; } = -1;
        public Project? State { get; init; }
        /// In the log of the Studio but not saved there yet.
        public IReadOnlyList<Edited> Unsaved { get; init; } = Array.Empty<Edited>();
        /// Not in the log of the Studio yet.
        public IReadOnlyList<Edit> Pending { get; init; } = Array.Empty<Edit>();
    }

    /// The project on a device that is not the Studio. The own edits show at once, on top of the last state of the Studio.
    /// One edit is on its way at a time, so the Studio never sees them in another order.
    /// No sockets, no threads and no clock.
    sealed class Replica : SharedProject
    {
        readonly Action changed;
        readonly List<Edit> pending;
        readonly List<Edited> unsaved;
        readonly HashSet<string> holding = new HashSet<string>();
        readonly HashSet<string> releasing = new HashSet<string>();
        Action<object>? send;
        Project state;
        string log;
        long seq;
        string openLog = "";
        bool welcomed;
        /// Everything that was missed has arrived.
        bool ready;
        /// The first pending edit has been sent.
        bool underway;
        /// Some of the own edits do not fit on the state right now.
        bool skipped;

        public Replica(SyncState from, Action changed, Notices notices) : base(from.State ?? new Project(), notices)
        {
            this.changed = changed;
            Id = from.Project;
            (log, seq) = (from.Log, from.State == null ? -1 : from.Seq);
            HasState = from.State != null;
            state = Project;
            Rules.Check(state);
            pending = from.Pending.ToList();
            unsaved = from.Unsaved.ToList();
            Show();
        }

        /// Of the project.
        public string Id { get; }

        /// False until the first project has arrived.
        public bool HasState { get; private set; }

        /// Edits the Studio has not saved yet.
        public int Waiting
        {
            get
            {
                lock (Gate)
                    return pending.Count + unsaved.Count;
            }
        }

        public SyncState Snapshot()
        {
            lock (Gate)
                return new SyncState { Project = Id, Log = log, Seq = seq, State = HasState ? state : null, Unsaved = unsaved.ToArray(), Pending = pending.ToArray() };
        }

        /// After Open for this project. Send must not block.
        public void Connect(string openLog, Action<object> send)
        {
            lock (Gate)
            {
                (this.openLog, this.send) = (openLog, send);
                (welcomed, ready, underway) = (false, false, false);
                send(new Join { Log = log, Seq = seq });
            }
        }

        public void Disconnect()
        {
            lock (Gate)
            {
                send = null;
                (welcomed, ready, underway) = (false, false, false);
                releasing.Clear();
                Held = Nobody;
                Moving = Nothing;
            }
        }

        public void Receive(object message)
        {
            lock (Gate)
            {
                if (message is Welcome welcome)
                {
                    Receive(welcome);
                    return;
                }
                if (!welcomed)
                    throw new ProtocolException("The Studio has not said welcome.");
                switch (message)
                {
                    case Edited edited:
                        Receive(edited);
                        break;
                    case Refused refused:
                        Receive(refused);
                        break;
                    case Saved saved:
                        if (unsaved.RemoveAll(e => e.Seq <= saved.Seq) > 0)
                            changed();
                        break;
                    case Held held:
                        Receive(held);
                        break;
                    case Drag drag:
                        if (drag.IsValid && drag.By != Me && Held.TryGetValue(drag.Part, out var by) && by == drag.By)
                            Moving = With(Moving, drag.Part, drag);
                        break;
                    default:
                        throw new ProtocolException("Not a message for this device.");
                }
            }
        }

        public override bool Hold(string part)
        {
            lock (Gate)
            {
                if (HeldByOther(part))
                    return false;
                releasing.Remove(part);
                if (holding.Add(part) && ready)
                    send!(new Hold { Part = part });
                return true;
            }
        }

        public override void Drag(Drag drag)
        {
            lock (Gate)
                if (ready && holding.Contains(drag.Part))
                    send!(drag);
        }

        public override void Release(string part)
        {
            lock (Gate)
            {
                if (!holding.Remove(part) || !ready)
                    return;
                releasing.Add(part);
                Pump();
            }
        }

        private protected override Edit Submit(Edit edit)
        {
            // The Studio would end the connection, again and again.
            if (Wire.SizeOf(edit) >= Connection.MostFromDevice)
                throw new FormatException("The edit is too large.");
            Project = Project.Apply(edit);
            pending.Add(edit);
            changed();
            Pump();
            return edit;
        }

        void Receive(Welcome welcome)
        {
            if (welcomed)
                throw new ProtocolException("A second welcome.");
            if (welcome.Project != null)
            {
                Check(() => Rules.Check(welcome.Project));
                state = welcome.Project;
                seq = welcome.Seq;
                HasState = true;
            }
            else if (welcome.Seq != seq || seq < 0)
                throw new ProtocolException("The state is missing.");
            Me = welcome.You;

            if (openLog != log)
            {
                // The Studio has started again. What it had not saved is gone there.
                pending.InsertRange(0, unsaved.Select(e => e.Edit));
                unsaved.Clear();
                log = openLog;
            }
            // Edits the Studio took just before the connection broke. With the state left out they follow one by one.
            if (welcome.Project != null)
            {
                var taken = pending.FindIndex(e => e.Id == welcome.Last) + 1;
                unsaved.AddRange(pending.Take(taken).Select(e => new Edited { Seq = seq, By = Me, Edit = e }));
                pending.RemoveRange(0, taken);
            }
            unsaved.RemoveAll(e => e.Seq <= welcome.Saved);
            welcomed = true;
            Show();
            changed();
        }

        void Receive(Edited edited)
        {
            if (edited.Seq != seq + 1)
                throw OutOfStep("An edit is missing.");
            try
            {
                state = state.Apply(edited.Edit);
            }
            catch (FormatException)
            {
                throw OutOfStep("An edit does not fit.");
            }
            seq++;
            var mine = edited.By == Me && pending.Count > 0 && pending[0].Id == edited.Edit.Id;
            if (mine)
            {
                pending.RemoveAt(0);
                unsaved.Add(edited);
                underway = false;
                History.Correct(edited.Edit.Id, edited.Edit);
            }
            if (!mine || skipped)
                Show();
            Moving = Without(Moving, part => edited.Edit.Changes.Any(c => c.Either.Id == part));
            if (edited.Over)
                Notices.Add(new Notice(NoticeKind.Overwritten, Edit: edited.Edit));
            changed();
            Pump();
        }

        void Receive(Refused refused)
        {
            if (!underway || pending.Count == 0 || pending[0].Id != refused.Id)
                return;
            underway = false;
            if (refused.Reason == RefusedFor.Invalid)
            {
                Notices.Add(new Notice(NoticeKind.Refused, Edit: pending[0]));
                History.Correct(refused.Id, null);
                pending.RemoveAt(0);
                Show();
                changed();
            }
            Pump();
        }

        void Receive(Held held)
        {
            Held = held.Parts;
            Moving = Without(Moving, part => !Held.ContainsKey(part));
            foreach (var part in holding.Where(HeldByOther).ToArray())
            {
                holding.Remove(part);
                Notices.Add(new Notice(NoticeKind.HoldLost, part));
            }
            // The first one ends the welcome. Before it, an own edit may still come back that would otherwise be sent twice.
            if (!ready)
            {
                ready = true;
                foreach (var part in holding)
                    send!(new Hold { Part = part });
            }
            Pump();
        }

        /// Sends the next edit, unless someone holds one of its parts. Then it waits, and the later ones with it.
        void Pump()
        {
            if (!ready)
                return;
            if (!underway && pending.Count > 0 && !HeldByOther(pending[0]))
            {
                underway = true;
                send!(pending[0]);
            }
            // The last edit of a piece has to arrive before the piece is free for others.
            foreach (var part in releasing.Where(p => !pending.Skip(underway ? 1 : 0).Any(e => e.Changes.Any(c => c.Either.Id == p))).ToArray())
            {
                releasing.Remove(part);
                send!(new Release { Part = part });
            }
        }

        /// The own edits on top of the state. One that does not fit stays pending: the Studio decides.
        void Show()
        {
            skipped = false;
            var shown = state;
            foreach (var edit in pending)
            {
                try
                {
                    shown = shown.Apply(edit);
                }
                catch (FormatException)
                {
                    skipped = true;
                }
            }
            Project = shown;
        }

        /// The next connection asks for the whole state.
        ProtocolException OutOfStep(string problem)
        {
            seq = -1;
            return new ProtocolException(problem);
        }

        static void Check(Action check)
        {
            try
            {
                check();
            }
            catch (Exception e) when (e is FormatException || e is NewerFormatException)
            {
                throw new ProtocolException("The project is not valid.");
            }
        }
    }
}
