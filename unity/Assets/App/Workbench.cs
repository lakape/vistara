using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.App
{
    /// What the user has chosen: a piece, a lamp, a note or a surface of a room.
    public sealed record Selection(string Id, bool IsSurface = false, PaintArea Area = PaintArea.Wall, int Wall = 0);

    public enum EyeHeight { Standing, Sitting, Child }

    /// An open project and what the user does with it, the same in the Studio and on a headset.
    /// Every change is an edit of the core, so undo, saving and other devices need nothing else.
    public abstract partial class Workbench : MonoBehaviour
    {
        [SerializeField] protected AppAssets assets = null!;
        [SerializeField] protected PanelSettings panel = null!;
        [SerializeField] protected StyleSheet style = null!;

        protected ProjectView view = null!;
        SharedProject? open;
        Edit? pending;
        (Project Project, Edit? Pending, IReadOnlyDictionary<string, Drag> Moving) drawn;
        Project shown = new Project();
        Warnings warnings = null!;
        Pins pins = null!;
        (Project? Project, float At, IReadOnlyList<Finding> Found) problems = (null, 0, Array.Empty<Finding>());
        Task<IReadOnlyList<Finding>>? checking;
        int? highest;
        bool seesOutside;

        /// What is drawn into the rooms for the user, and does not belong to the home.
        public Transform Signs { get; private set; } = null!;
        public Selection? Selected { get; private set; }
        /// With what is being changed right now.
        public Project Project => shown;
        public bool IsLoading => view.Loading > 0;
        /// How many pieces are ready while a home is being prepared.
        public (int Done, int All) Preparing => view.Pieces;
        public bool HasPreview => pending != null;
        public bool IsOpen => Shared != null;
        public Tape Tape { get; private set; } = null!;
        /// The next point that is chosen gets a note.
        public bool PlacesNote { get; private set; }
        /// The user adds a piece that the scan has missed, first its kind and then its place.
        public (bool IsOn, string? Kind) Missing { get; private set; }
        /// A click is a place, and chooses nothing.
        public bool Places => PlacesNote || Missing.IsOn;

        /// The levels of the storeys, and the one the user is on or looks at.
        public IReadOnlyList<double> Levels { get; private set; } = Array.Empty<double>();
        public abstract int Storey { get; set; }

        /// Hides the storeys above this one, as if the home was taken apart. Null to see all.
        protected int? Highest
        {
            get => highest;
            set
            {
                if (highest == value)
                    return;
                highest = value;
                Reveal();
                if (Selected != null && !IsSeen(Selected.Id))
                    Select(null);
            }
        }

        public bool IsSeen(Vec3 place) => highest == null || Storeys.At(Levels, place.Y) <= highest;

        bool IsSeen(string id) => shown.Rooms.FirstOrDefault(r => r.Id == id) is { } room ? IsSeen(room)
            : shown.Furniture.FirstOrDefault(f => f.Id == id) is { } piece ? IsSeen(piece) : !(shown.Lights.FirstOrDefault(l => l.Id == id) is { } lamp) || IsSeen(lamp);

        bool IsSeen(Part part) => part switch
        {
            Room room => IsSeen(new Vec3(0, room.Level, 0)),
            Furniture { Source: FurnitureSource.Outside } => seesOutside,
            Furniture piece => IsSeen(piece.Position),
            Core.Light lamp => IsSeen(shown.Furniture.FirstOrDefault(f => f.Id == lamp.Furniture)?.Position ?? lamp.Position),
            _ => true,
        };

        /// The user stands in the home and does not look at it from above.
        public virtual bool IsInside => true;

        /// The outside covers the rooms, so from above it is only there while the user wants it.
        public bool ShowsOutside { get; set; }

        public Furniture? Outside => shown.Furniture.FirstOrDefault(f => f.Source == FurnitureSource.Outside);

        public void ChooseOutside()
        {
            if (!(Outside is { } outside))
                return;
            ShowsOutside = true;
            Select(new Selection(outside.Id));
        }

        /// Whether a part is on a storey or below it.
        public bool IsUpTo(Part part, int storey)
        {
            if (part is Furniture { Source: FurnitureSource.Outside })
                return false;
            var before = highest;
            highest = storey;
            try
            {
                return IsSeen(part);
            }
            finally
            {
                highest = before;
            }
        }

        void Reveal() => view.Reveal(IsSeen);

        /// Draws the home for somebody else, without what the user has chosen to see. Null for a picture without the home. The next picture of the user is as if nothing had been.
        public void Glimpse(Func<Part, bool>? isSeen, Action draw)
        {
            var was = view.gameObject.activeSelf;
            try
            {
                Signs.gameObject.SetActive(false);
                view.PauseReal(true);
                view.gameObject.SetActive(isSeen != null);
                if (isSeen != null)
                    view.Reveal(isSeen);
                draw();
            }
            finally
            {
                Signs.gameObject.SetActive(true);
                view.PauseReal(false);
                view.gameObject.SetActive(was);
                Reveal();
            }
        }

        /// The room of a storey that is nearest to a place.
        public Room? RoomOn(int storey, Vector3 at) => shown.Rooms.Where(r => Storeys.At(Levels, r.Level) == storey)
            .OrderBy(r => RoomMesh.Inside(r, at) ? 0 : 1).ThenBy(r => Tracing.Distance(new Vec2(r.Floor.Average(c => c.X), r.Floor.Average(c => c.Y)), new Vec2(at.ToVistara().X, at.ToVistara().Z))).FirstOrDefault();

        public bool ShowsProblems
        {
            get => PlayerPrefs.GetInt("problems", 1) != 0;
            set => PlayerPrefs.SetInt("problems", value ? 1 : 0);
        }

        /// Which way the home lies in the picture.
        public bool ShowsAxes
        {
            get => PlayerPrefs.GetInt("axes", 1) != 0;
            set => PlayerPrefs.SetInt("axes", value ? 1 : 0);
        }

        /// What does not fit, also while a piece is being moved. Worked out beside the pictures and at most 10 times a second: in a large home it takes longer than a picture may.
        public IReadOnlyList<Finding> Problems
        {
            get
            {
                if (!ShowsProblems)
                    return Array.Empty<Finding>();
                if (checking is { IsCompleted: true } done)
                {
                    checking = null;
                    if (done.Status == TaskStatus.RanToCompletion)
                        problems.Found = done.Result;
                    else
                        Debug.LogException(done.Exception);
                }
                if (checking == null && !ReferenceEquals(problems.Project, shown) && Time.unscaledTime > problems.At + 0.1f)
                {
                    var project = shown;
                    (problems.Project, problems.At) = (project, Time.unscaledTime);
                    checking = Task.Run(() => Checks.Find(project));
                }
                return problems.Found;
            }
        }

        protected abstract SharedProject? Shared { get; }
        protected abstract ProjectFolder? Folder { get; }
        /// A key of the texts.
        protected abstract void Say(string key);
        /// The one the user is in or looks at.
        protected abstract Room? RoomInView();
        /// Turns to what the user has chosen from a list.
        protected virtual void LookAt(Vector3 place) { }
        /// Another project is open than before.
        protected virtual void Opened() { }

        /// Setup fills the scene with it.
        public void Use(AppAssets assets, PanelSettings panel, StyleSheet style) => (this.assets, this.panel, this.style) = (assets, panel, style);

        protected void Begin()
        {
            Texts.Load(assets);
            view = ProjectView.Create(assets);
            Signs = new GameObject("Signs").transform;
            (warnings, pins, Tape) = (new Warnings(this, assets), new Pins(this, assets), new Tape(assets, Signs));
        }

        /// Signs turn to the camera, so they come after it has moved.
        protected void DrawSigns(Camera eye, bool warns = true)
        {
            warnings.Update(eye, warns);
            pins.Update(eye, warns);
            Tape.Update(eye);
        }

        protected void Draw()
        {
            if (!ReferenceEquals(open, Shared))
            {
                Forget();
                open = Shared;
                if (open == null)
                    return;
                Redraw(open);
                Opened();
            }
            else if (open != null)
                Redraw(open);
            if (seesOutside == (IsInside || ShowsOutside))
                return;
            seesOutside = !seesOutside;
            Reveal();
            if (!seesOutside && SelectedFurniture is { Source: FurnitureSource.Outside })
                Select(null);
        }

        void Forget()
        {
            (open, pending, Selected, drawn, shown, highest, Levels) = (null, null, null, default, new Project(), null, Array.Empty<double>());
            if (view != null)
                view.Clear();
            (PlacesNote, Missing, ShowsOutside) = (false, default, false);
            (problems, checking) = ((null, 0, Array.Empty<Finding>()), null);
            if (Tape != null)
                Tape.IsOn = false;
        }

        void Redraw(SharedProject shared)
        {
            var now = (shared.Project, pending, shared.Moving);
            if (ReferenceEquals(now.Project, drawn.Project) && ReferenceEquals(now.pending, drawn.Pending) && ReferenceEquals(now.Moving, drawn.Moving))
                return;
            drawn = now;
            var next = now.Project;
            foreach (var drag in now.Moving.Values.Where(d => d.Part != pending?.Changes[0].Either.Id))
                if (next.Furniture.FirstOrDefault(f => f.Id == drag.Part) is { } piece)
                    next = next.Apply(Arranging.Replace(next, piece, piece with { Position = drag.Position, Rotation = drag.Rotation, Size = drag.Size ?? piece.Size }));
            if (pending != null)
                try
                {
                    next = next.Apply(pending);
                }
                catch (FormatException)
                {
                    // Another device has deleted what it needs.
                    pending = null;
                }
            if (!ReferenceEquals(shown.Rooms, next.Rooms) || !ReferenceEquals(shown.Plans, next.Plans))
                Levels = Storeys.Of(next);
            shown = next;
            view.Show(next, Folder!);
            Reveal();
            if (Selected != null && !Exists(Selected))
                Selected = null;
        }

        bool Exists(Selection s) => s.IsSurface ? shown.Rooms.Any(r => r.Id == s.Id && s.Wall < Math.Max(1, r.Walls.Count))
            : shown.Furniture.Any(f => f.Id == s.Id) || shown.Lights.Any(l => l.Id == s.Id) || shown.Notes.Any(n => n.Id == s.Id);

        protected void Tell(Notice notice) => Say(notice.Kind switch
        {
            NoticeKind.Overwritten => "notice.overwritten",
            NoticeKind.Refused => "notice.refused",
            NoticeKind.HoldLost => "notice.held",
            NoticeKind.ScanRefused => "studio.import.failed",
            _ => "notice.storage",
        });

        // Selection

        public void Select(Selection? selection)
        {
            Commit();
            Selected = selection;
        }

        /// What a ray has met. The same surface again means none of them, as in a room there is no empty place to choose.
        public void Choose(Ray ray, RaycastHit? hit)
        {
            if (PlacesNote)
            {
                if (hit is { } place)
                    AddNote(place);
                return;
            }
            if (Missing.IsOn)
            {
                if (hit is { } place && Missing.Kind is { } kind)
                    AddMissing(kind, place);
                return;
            }
            if (pins.Find(ray) is { } note && !(hit?.distance < note.Far))
            {
                Select(new Selection(note.Id));
                return;
            }
            var part = hit?.collider.GetComponentInParent<PartRef>();
            var chosen = part == null ? null : new Selection(part.Id, part.IsSurface, part.Area, part.Wall);
            Select(chosen is { IsSurface: true } && chosen == Selected ? null : chosen);
        }

        public void Choose(Finding finding)
        {
            Select(new Selection(finding.Furniture));
            LookAt(finding.Place.ToUnity());
        }

        public void Choose(Furniture piece)
        {
            Select(new Selection(piece.Id));
            LookAt(piece.Position.ToUnity());
        }

        public void Choose(Note note)
        {
            Select(new Selection(note.Id));
            if (Arranging.PlaceOf(shown, note) is { } place)
                LookAt(place.ToUnity());
        }

        public Note? SelectedNote => Selected == null || Selected.IsSurface ? null : shown.Notes.FirstOrDefault(n => n.Id == Selected.Id);

        public Furniture? SelectedFurniture => Selected == null || Selected.IsSurface ? null : shown.Furniture.FirstOrDefault(f => f.Id == Selected.Id);

        /// The lamp itself, or the one in the selected piece.
        public Core.Light? SelectedLight => Selected == null || Selected.IsSurface ? null : shown.Lights.FirstOrDefault(l => l.Id == Selected.Id || l.Furniture == Selected.Id);

        public Room? SelectedRoom => Selected is { IsSurface: true } ? shown.Rooms.FirstOrDefault(r => r.Id == Selected.Id) : null;

        public GameObject? SelectedObject => Selected == null ? null : Selected.IsSurface ? view.Find(Selected.Id, Selected.Area, Selected.Wall) : view.Find(Selected.Id);

        // Tools: only one at a time

        public void Measure(bool on) => (Tape.IsOn, PlacesNote, Missing) = (on, false, default);

        public void PlaceNote(bool on)
        {
            Select(null);
            (Tape.IsOn, PlacesNote, Missing) = (false, on, default);
        }

        public void PlaceMissing(bool on, string? kind = null)
        {
            Select(null);
            (Tape.IsOn, PlacesNote, Missing) = (false, false, (on, kind));
        }

        // Changes

        static T Saved<T>(string id, IEnumerable<T> parts) where T : Part => parts.First(p => p.Id == id);

        /// Shows a change while the user is still moving something. Commit makes it one step.
        public void Preview(Func<Project, Edit?> change)
        {
            var shared = Shared!;
            var edit = change(shared.Project);
            if (edit != null && shared.Project.Furniture.FirstOrDefault(f => f.Id == edit.Changes[0].Either.Id) is { } held)
            {
                if (!shared.Hold(held.Id))
                {
                    pending = null;
                    Say("notice.held");
                    return;
                }
                if (edit.Changes[0].After is Furniture now)
                    shared.Drag(new Drag { Part = now.Id, Position = now.Position, Rotation = now.Rotation, Size = now.Size });
            }
            pending = edit;
        }

        public void Commit()
        {
            if (pending == null || Shared == null)
                return;
            var edit = pending;
            pending = null;
            Apply(edit);
            Release(edit);
        }

        public void Cancel()
        {
            if (pending == null)
                return;
            Release(pending);
            pending = null;
        }

        void Release(Edit edit)
        {
            foreach (var piece in edit.Changes.Select(c => c.Either).OfType<Furniture>())
                Shared?.Release(piece.Id);
        }

        public void Do(Func<Project, Edit?> change)
        {
            Commit();
            if (change(Shared!.Project) is { } edit)
                Apply(edit);
        }

        void Apply(Edit edit)
        {
            try
            {
                if (!Shared!.Edit(edit))
                    Say("notice.held");
            }
            catch (FormatException)
            {
                Say("notice.refused");
            }
            Draw();
        }

        /// The same change to the newest version of a piece.
        public Func<Project, Edit?> Piece(string id, Func<Furniture, Furniture> change) => project =>
        {
            // Another device can delete it while the user still holds it.
            if (!(project.Furniture.FirstOrDefault(f => f.Id == id) is { } before))
                return null;
            var after = change(before);
            return after == before ? null : Arranging.Replace(project, before, after);
        };

        public Func<Project, Edit?> Lamp(string id, Func<Core.Light, Core.Light> change) => project =>
            project.Lights.FirstOrDefault(l => l.Id == id) is { } before ? Edit.Of(Change.Replace(before, change(before))) : null;

        public Func<Project, Edit?> Day(Func<Daylight, Daylight> change) => project => Edit.Of(Change.Replace(project.Daylight, change(project.Daylight)));

        public virtual void Undo()
        {
            Cancel();
            Tape.Restart();
            Shared?.Undo();
        }

        public void Redo()
        {
            Cancel();
            Tape.Restart();
            Shared?.Redo();
        }

        public virtual void Delete()
        {
            if (SelectedFurniture is { } piece)
                Do(p => Arranging.Delete(p, Saved(piece.Id, p.Furniture)));
            else if (SelectedLight is { } lamp)
                Do(p => Edit.Of(Change.Delete(Saved(lamp.Id, p.Lights))));
            else if (SelectedNote is { } note)
                Do(p => Edit.Of(Change.Delete(Saved(note.Id, p.Notes))));
        }

        public void Duplicate()
        {
            if (!(SelectedFurniture is { } piece))
                return;
            var copy = "";
            Do(p =>
            {
                var (edit, id) = Arranging.Duplicate(p, Saved(piece.Id, p.Furniture));
                copy = id;
                return edit;
            });
            Select(new Selection(copy));
        }

        /// Hangs in the middle of the room.
        public void AddLamp()
        {
            var room = shown.Rooms.FirstOrDefault(r => r.Id == Selected?.Id) ?? RoomInView();
            if (room == null)
                return;
            var middle = new Vec3(room.Floor.Average(c => c.X), room.Level + room.Height - 0.4, room.Floor.Average(c => c.Y));
            var lamp = new Core.Light { Id = Part.NewId(), Position = middle, Lumen = 1100 };
            Do(_ => Edit.Of(Change.Add(lamp)));
            Select(new Selection(lamp.Id));
        }

        /// From the storey in view to the one above it, or from below if it is the highest.
        public void AddStairs()
        {
            if (!(RoomInView() is { } room))
                return;
            var below = Storeys.At(Levels, room.Level) - 1;
            if (!((Stairs.Suggest(shown, room) ?? (below >= 0 && RoomOn(below, RoomMesh.FreeSpot(room)) is { } low ? Stairs.Suggest(shown, low) : null)) is { } stairs))
            {
                Say("stairs.no_room");
                return;
            }
            Do(_ => Edit.Of(Change.Add(stairs)));
            Select(new Selection(stairs.Id));
        }

        void AddMissing(string kind, RaycastHit hit)
        {
            Missing = default;
            var piece = Kinds.Missed(shown, kind, hit.point.ToVistara());
            Do(_ => Edit.Of(Change.Add(piece)));
            Select(new Selection(piece.Id));
        }

        void AddNote(RaycastHit hit)
        {
            var part = hit.collider.GetComponentInParent<PartRef>();
            var piece = part == null || part.IsSurface ? null : shown.Furniture.FirstOrDefault(f => f.Id == part.Id);
            var note = Arranging.Pin(hit.point.ToVistara(), piece);
            PlacesNote = false;
            Do(_ => Edit.Of(Change.Add(note)));
            Select(new Selection(note.Id));
        }

        /// Null if nothing changes or the note is gone.
        public Func<Project, Edit?> Noted(string id, Func<Note, Note> change) => project =>
            project.Notes.FirstOrDefault(n => n.Id == id) is { } before && change(before) is var after && after != before ? Edit.Of(Change.Replace(before, after)) : null;

        public void Paint(PaintArea area, string color)
        {
            if (Selected is { IsSurface: true } s)
                Do(p => Arranging.Paint(p, Saved(s.Id, p.Rooms), area, s.Wall, color));
        }

        /// Another look for the selected surface, or for all walls of its room.
        public Func<Project, Edit?> Cover(PaintArea area, Func<Core.Material, Core.Material> look) => project =>
            Selected is { IsSurface: true } s && project.Rooms.FirstOrDefault(r => r.Id == s.Id) is { } room ? Arranging.Cover(project, room, area, s.Wall, look) : null;

        /// The measured line is so long in reality. Corrects a scale, and never turns a home into another one.
        public bool SetLength(double metres)
        {
            var by = metres / (Tape.Metres ?? 0);
            if (!Tape.IsDone || !(by > 1 / MostScale && by < MostScale))
                return false;
            Do(p => Scaling(p, by));
            Tape.Scale((float)by);
            Scaled((float)by);
            return true;
        }

        protected virtual Edit Scaling(Project project, double by) => Arranging.Scale(project, by);

        protected virtual double MostScale => 5;

        /// The camera has to stay where it is in the home.
        protected virtual void Scaled(float by) { }

        /// Clockwise seen from above.
        public static Rotation Turned(Rotation rotation, float degrees) =>
            (Quaternion.AngleAxis(degrees, Vector3.up) * rotation.ToUnity()).normalized.ToVistara();
    }

    /// The frame around a selected piece and the tint of a selected surface.
    public sealed class Marker
    {
        readonly Workbench work;
        readonly AppAssets assets;
        readonly GameObject frame, rooms;
        IReadOnlyList<Room>? outlined;
        MeshRenderer? marked;
        Selection? last;
        float since;

        public Marker(Workbench work, AppAssets assets)
        {
            (this.work, this.assets) = (work, assets);
            frame = new GameObject("Selection");
            frame.transform.SetParent(work.Signs, false);
            var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2 & 1) - 0.5f)).ToArray();
            var mesh = new UnityEngine.Mesh { vertices = corners };
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 }, MeshTopology.Lines, 0);
            frame.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = frame.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = assets.line;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            frame.SetActive(false);
            rooms = new GameObject("Rooms");
            rooms.transform.SetParent(work.Signs, false);
            rooms.AddComponent<MeshFilter>().sharedMesh = new UnityEngine.Mesh();
            var over = new UnityEngine.Material(assets.letters) { mainTexture = Texture2D.whiteTexture };
            over.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.Always);
            rooms.AddComponent<MeshRenderer>().sharedMaterial = over;
            rooms.SetActive(false);
        }

        /// The outside covers the rooms that it has to lie around, so their edges shine through.
        void Outline(bool isOn)
        {
            rooms.SetActive(isOn);
            if (!isOn || ReferenceEquals(outlined, work.Project.Rooms))
                return;
            outlined = work.Project.Rooms;
            var ends = new List<Vector3>();
            foreach (var room in outlined)
                for (var i = 0; i < room.Floor.Count; i++)
                {
                    var (from, to) = (room.Floor[i], room.Floor[(i + 1) % room.Floor.Count]);
                    var (low, high) = (room.Level, room.Level + room.Height);
                    ends.AddRange(new[] { from.ToUnity(low), to.ToUnity(low), from.ToUnity(high), to.ToUnity(high), from.ToUnity(low), from.ToUnity(high) });
                }
            var mesh = rooms.GetComponent<MeshFilter>().sharedMesh;
            mesh.Clear();
            mesh.SetVertices(ends);
            mesh.SetColors(Enumerable.Repeat(new Color(1, 0.55f, 0.1f), ends.Count).ToArray());
            mesh.SetIndices(Enumerable.Range(0, ends.Count).ToArray(), MeshTopology.Lines, 0);
        }

        public void Update()
        {
            var selected = work.SelectedObject;
            var furniture = work.SelectedFurniture;
            Outline(furniture is { Source: FurnitureSource.Outside });
            frame.SetActive(selected != null && !work.Selected!.IsSurface);
            if (frame.activeSelf)
            {
                frame.transform.SetPositionAndRotation(selected!.transform.position, selected.transform.rotation);
                frame.transform.localScale = furniture != null ? furniture.Size.SizeToUnity() + Vector3.one * 0.01f : Vector3.one * 0.2f;
            }
            if (work.Selected != last)
                (last, since) = (work.Selected, Time.unscaledTime);
            // Only for a moment: the tint would change the colour that the user is choosing.
            var surface = selected != null && work.Selected!.IsSurface && Time.unscaledTime < since + 1 ? selected.GetComponent<MeshRenderer>() : null;
            if (surface == marked)
                return;
            if (marked != null)
                marked.sharedMaterials = new[] { marked.sharedMaterials[0] };
            marked = surface;
            if (marked != null)
                marked.sharedMaterials = new[] { marked.sharedMaterial, assets.highlight };
        }
    }
}

namespace System.Runtime.CompilerServices
{
    /// Lets Unity compile records.
    static class IsExternalInit { }
}
