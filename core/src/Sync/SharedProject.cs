using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core.Sync
{
    public enum NoticeKind
    {
        /// Edit replaced a version its maker had not seen. The replaced version is its Before, and undo on the device that made it brings it back.
        Overwritten,
        /// The Studio could not apply Edit, for example because a material it uses was deleted.
        Refused,
        /// Someone else took the piece Id first.
        HoldLost,
        /// The scan Id is complete in the Studio.
        ScanArrived,
        /// The scan Id is damaged or too large.
        ScanRefused,
        /// The disk is full or cannot be written. It is tried again.
        StorageFailed,
    }

    public sealed record Notice(NoticeKind Kind, string? Id = null, Edit? Edit = null);

    /// What the app should tell the user. The app empties it, for example once per frame.
    public sealed class Notices
    {
        const int Most = 1000;
        readonly ConcurrentQueue<Notice> queue = new ConcurrentQueue<Notice>();

        public bool TryTake(out Notice notice) => queue.TryDequeue(out notice!);

        internal void Add(Notice notice)
        {
            queue.Enqueue(notice);
            while (queue.Count > Most)
                queue.TryDequeue(out _);
        }
    }

    /// One project on several devices. The Studio and every other app use it in the same way.
    /// Safe from every thread. What it returns never changes, so an app compares it with the last frame to see what is new.
    public abstract class SharedProject
    {
        protected static readonly IReadOnlyDictionary<string, int> Nobody = new Dictionary<string, int>();
        protected static readonly IReadOnlyDictionary<string, Drag> Nothing = new Dictionary<string, Drag>();

        private protected readonly object Gate = new object();
        private protected readonly History History = new History();
        private protected readonly Notices Notices;

        private protected SharedProject(Project project, Notices notices) => (Project, Notices) = (project, notices);

        /// As the user should see it, with the own edits.
        public Project Project { get; private protected set; }

        /// The number of this device. The Studio is 0.
        public int Me { get; private protected set; }

        /// Held parts and who holds them.
        public IReadOnlyDictionary<string, int> Held { get; private protected set; } = Nobody;

        /// Where pieces are that others move right now.
        public IReadOnlyDictionary<string, Drag> Moving { get; private protected set; } = Nothing;

        /// Applies the edit at once and sends it. False if someone else holds one of the parts.
        /// Throws FormatException if the edit breaks a rule.
        public bool Edit(Edit edit)
        {
            lock (Gate)
            {
                if (HeldByOther(edit))
                    return false;
                History.Add(Submit(edit));
                return true;
            }
        }

        /// False if there is nothing to undo, or someone else holds the piece or has changed it since.
        public bool Undo() => Turn(true);

        public bool Redo() => Turn(false);

        /// Locks a part for the others. False if someone else holds it. Whoever holds a part calls Drag at least every few seconds.
        public abstract bool Hold(string part);

        /// Shows the others where the held part is. The final place is an ordinary edit.
        public abstract void Drag(Drag drag);

        /// After the final edit.
        public abstract void Release(string part);

        bool Turn(bool undo)
        {
            lock (Gate)
            {
                var next = undo ? History.NextUndo : History.NextRedo;
                if (next == null || HeldByOther(next))
                    return false;
                var edit = undo ? History.Undo(Project) : History.Redo(Project);
                if (edit == null)
                    return false;
                try
                {
                    Submit(edit);
                    return true;
                }
                catch (FormatException)
                {
                    // Something else needs the part by now, for example a wall the material that is taken back.
                    History.Correct(edit.Id, null);
                    return false;
                }
            }
        }

        /// Returns the edit with what was really there before.
        private protected abstract Edit Submit(Edit edit);

        private protected bool HeldByOther(Edit edit) => edit.Changes.Any(c => HeldByOther(c.Either.Id));

        private protected bool HeldByOther(string part) => Held.TryGetValue(part, out var by) && by != Me;

        private protected static IReadOnlyDictionary<string, T> Without<T>(IReadOnlyDictionary<string, T> from, Func<string, bool> remove) =>
            from.Keys.Any(remove) ? from.Where(p => !remove(p.Key)).ToDictionary(p => p.Key, p => p.Value) : from;

        private protected static IReadOnlyDictionary<string, T> With<T>(IReadOnlyDictionary<string, T> from, string key, T value) =>
            new Dictionary<string, T>(from) { [key] = value };
    }
}
