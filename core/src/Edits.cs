using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Vistara.Core
{
    /// One step for the user, made of changes that belong together. Undo and sync use nothing else.
    public sealed record Edit
    {
        public string Id { get; init; } = Part.NewId();
        public IReadOnlyList<Change> Changes { get; init; } = Array.Empty<Change>();

        public static Edit Of(params Change[] changes) => new Edit { Changes = changes };
    }

    /// A part before and after. No Before: it is new. No After: it is deleted.
    [JsonConverter(typeof(ChangeConverter))]
    public sealed record Change
    {
        Change(Part? before, Part? after) => (Before, After) = (before, after);

        public Part? Before { get; }
        public Part? After { get; }
        public Part Either => After ?? Before!;

        public static Change Add(Part part) => new Change(null, part);
        public static Change Delete(Part part) => new Change(part, null);
        public static Change Replace(Part before, Part after) => Between(before, after);

        public Change Reverse() => new Change(After, Before);

        internal static Change Between(Part? before, Part? after)
        {
            if (before == null && after == null)
                throw new FormatException("A change needs a part.");
            if (before != null && after != null && (before.Id != after.Id || before.GetType() != after.GetType()))
                throw new FormatException("A change cannot turn a part into another one.");
            return new Change(before, after);
        }
    }

    public static class Editing
    {
        /// The project after the edit. Refuses an edit that breaks a rule and leaves the project as it was.
        /// The last change to a part wins: Before is not compared.
        public static Project Apply(this Project project, Edit edit)
        {
            foreach (var change in edit.Changes)
                project = Apply(project, change);
            Rules.Check(project);
            return project;
        }

        static Project Apply(Project p, Change change) => change.Either switch
        {
            Room _ => p with { Rooms = Apply(p.Rooms, change) },
            Material _ => p with { Materials = Apply(p.Materials, change) },
            Furniture _ => p with { Furniture = Apply(p.Furniture, change) },
            Light _ => p with { Lights = Apply(p.Lights, change) },
            Plan _ => p with { Plans = Apply(p.Plans, change) },
            Note _ => p with { Notes = Apply(p.Notes, change) },
            Daylight _ => p with { Daylight = change.After as Daylight ?? throw new FormatException("Daylight cannot be deleted.") },
            _ => throw new FormatException("This part cannot be edited."),
        };

        static IReadOnlyList<T> Apply<T>(IReadOnlyList<T> parts, Change change) where T : Part
        {
            var id = change.Either.Id;
            var after = (T?)change.After;
            if (after == null)
                return parts.Where(p => p.Id != id).ToArray();
            return parts.Any(p => p.Id == id) ? parts.Select(p => p.Id == id ? after : p).ToArray() : parts.Append(after).ToArray();
        }

        /// What turns one version into the other.
        public static Edit Between(Project before, Project after)
        {
            var (old, now) = (Rules.Parts(before).ToDictionary(p => p.Id), Rules.Parts(after).ToDictionary(p => p.Id));
            return new Edit
            {
                Changes = now.Values.Where(p => !old.TryGetValue(p.Id, out var was) || (!ReferenceEquals(was, p) && !Same(was, p))).Select(p => Change.Between(old.TryGetValue(p.Id, out var was) ? was : null, p))
                    .Concat(old.Values.Where(p => !now.ContainsKey(p.Id)).Select(Change.Delete)).ToArray(),
            };
        }

        internal static bool Same(Part? a, Part? b) =>
            a == null || b == null ? a == b : a.GetType() == b.GetType() && Json.Write(a) == Json.Write(b);
    }

    /// Undo and redo of the edits made on this device.
    public sealed class History
    {
        Stack<Edit> undo = new Stack<Edit>();
        Stack<Edit> redo = new Stack<Edit>();

        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        public void Add(Edit edit)
        {
            undo.Push(edit);
            redo.Clear();
        }

        /// The edit to apply and send, or null if someone else has changed all of it since.
        public Edit? Undo(Project project) => Turn(undo, redo, project);

        public Edit? Redo(Project project) => Turn(redo, undo, project);

        internal Edit? NextUndo => CanUndo ? undo.Peek() : null;
        internal Edit? NextRedo => CanRedo ? redo.Peek() : null;

        /// The Studio took the edit in a different form, or refused it.
        internal void Correct(string id, Edit? taken)
        {
            undo = Correct(undo);
            redo = Correct(redo);

            Stack<Edit> Correct(Stack<Edit> edits) =>
                new Stack<Edit>(edits.Reverse().Select(e => e.Id == id ? taken : e).OfType<Edit>());
        }

        // What someone else changed in the meantime stays: undo never takes back the work of another person.
        static Edit? Turn(Stack<Edit> from, Stack<Edit> to, Project project)
        {
            if (from.Count == 0)
                return null;
            var parts = Rules.Parts(project).ToDictionary(p => p.Id);
            var changes = from.Pop().Changes
                .Where(c => Editing.Same(parts.TryGetValue(c.Either.Id, out var now) ? now : null, c.After))
                .Select(c => c.Reverse()).Reverse().ToArray();
            if (changes.Length == 0)
                return null;
            var edit = Edit.Of(changes);
            to.Push(edit);
            return edit;
        }
    }

    /// { "kind": "furniture", "before": {...}, "after": {...} }
    sealed class ChangeConverter : JsonConverter<Change>
    {
        static readonly Dictionary<string, Type> Kinds =
            new[] { typeof(Room), typeof(Material), typeof(Furniture), typeof(Light), typeof(Plan), typeof(Note), typeof(Daylight) }.ToDictionary(t => t.Name.ToLowerInvariant());

        public override void WriteJson(JsonWriter writer, Change? change, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("kind");
            writer.WriteValue(change!.Either.GetType().Name.ToLowerInvariant());
            Write("before", change.Before);
            Write("after", change.After);
            writer.WriteEndObject();

            void Write(string name, Part? part)
            {
                if (part == null)
                    return;
                writer.WritePropertyName(name);
                serializer.Serialize(writer, part);
            }
        }

        public override Change ReadJson(JsonReader reader, Type type, Change? existing, bool hasExisting, JsonSerializer serializer)
        {
            var json = JObject.Load(reader);
            if (!Kinds.TryGetValue((string?)json["kind"] ?? "", out var kind))
                throw new JsonSerializationException("Unknown kind of part.");
            return Change.Between(Read("before"), Read("after"));

            Part? Read(string name) => (Part?)json[name]?.ToObject(kind, serializer);
        }
    }
}
