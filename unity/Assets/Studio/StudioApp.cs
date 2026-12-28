using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.Studio
{
    /// What the user has clicked: a piece, a lamp or a surface of a room.
    public sealed record Selection(string Id, bool IsSurface = false, PaintArea Area = PaintArea.Wall, int Wall = 0);

    /// The open project and what the user does with it. Every change is an edit of the core, so undo, saving and other devices need nothing else.
    public sealed class StudioApp : MonoBehaviour
    {
        [SerializeField] AppAssets assets = null!;
        [SerializeField] PanelSettings panel = null!;
        [SerializeField] StyleSheet style = null!;

        ProjectView view = null!;
        Interface ui = null!;
        ProjectFolder? folder;
        StudioServer? server;
        Edit? pending;
        (Project Project, Edit? Pending, IReadOnlyDictionary<string, Drag> Moving) drawn;
        Project shown = new Project();

        public Rig Rig { get; private set; } = null!;
        public Selection? Selected { get; private set; }
        public StudioServer? Server => server;
        public bool IsOpen => server != null;
        public string Path => folder?.Path ?? "";
        /// With what is being changed right now.
        public Project Project => shown;
        public bool IsLoading => view.Loading > 0;
        /// What takes a while, as a key of the texts. Null if nothing does.
        public string? Busy { get; private set; }
        public float Progress { get; private set; }
        public bool HasPreview => pending != null;

        /// For tests: no port in the network and an own folder for the keys.
        public static bool IsPrivate { get; set; }
        static string Keys => System.IO.Path.Combine(Application.persistentDataPath, "identity");
        public static string Projects => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Vistara");

        /// Setup fills the scene with it.
        public void Use(AppAssets assets, PanelSettings panel, StyleSheet style) => (this.assets, this.panel, this.style) = (assets, panel, style);

        void Awake()
        {
            Texts.Load(assets);
            view = ProjectView.Create(assets);
            Rig = Rig.Create(this);
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.rootVisualElement.styleSheets.Add(style);
            ui = new Interface(this, document.rootVisualElement);
            gameObject.AddComponent<Hands>().Begin(this, ui, assets);

            var look = ScriptableObject.CreateInstance<VolumeProfile>();
            look.Add<Tonemapping>(true).mode.value = TonemappingMode.Neutral;
            var volume = new GameObject("Look").AddComponent<Volume>();
            (volume.isGlobal, volume.sharedProfile) = (true, look);

            // Vistara <folder of a project>
            if (!Application.isEditor && Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(IsProject) is { } path)
                Open(path);
        }

        void OnDestroy() => Close();

        void Update()
        {
            if (server != null)
            {
                while (server.Notices.TryTake(out var notice))
                    Tell(notice);
                Draw();
            }
            ui.Update();
        }

        void Draw()
        {
            var now = (server!.Shared.Project, pending, server.Shared.Moving);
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
            shown = next;
            view.Show(next, folder!);
            if (Selected != null && !Exists(Selected))
                Selected = null;
        }

        bool Exists(Selection s) => s.IsSurface ? shown.Rooms.Any(r => r.Id == s.Id && s.Wall < Math.Max(1, r.Walls.Count))
            : shown.Furniture.Any(f => f.Id == s.Id) || shown.Lights.Any(l => l.Id == s.Id);

        // Projects

        public static bool IsProject(string path) => File.Exists(System.IO.Path.Combine(path, "project.json"));
        public static bool IsScan(string path) => File.Exists(System.IO.Path.Combine(path, "scan.json"));

        public bool Open(string path)
        {
            try
            {
                var next = new ProjectFolder(path);
                next.Load();
                Close();
                server = new StudioServer(next, Identity.Open(IsPrivate ? System.IO.Path.Combine(path, "cache", "identity") : Keys), IsPrivate ? 0 : StudioServer.DefaultPort, !IsPrivate);
                folder = next;
                Draw();
                Rig.Frame(shown);
                return true;
            }
            catch (NewerFormatException)
            {
                ui.Say("studio.open.newer");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is ArgumentException)
            {
                ui.Say("studio.open.failed");
            }
            return false;
        }

        /// Saves.
        public void Close()
        {
            server?.Dispose();
            (server, folder, pending, Selected, drawn, shown) = (null, null, null, null, default, new Project());
            if (view != null)
                view.Clear();
        }

        /// A new project from the folder of a scan. The scan is copied, its folder stays as it is.
        public async Task<bool> New(string scanFolder, string? into = null)
        {
            if (Busy != null)
                return false;
            (Busy, Progress) = ("studio.importing", 0);
            string? started = null;
            try
            {
                var scan = ProjectFolder.ReadScan(scanFolder);
                var target = into ?? Free(System.IO.Path.Combine(Projects, DateTime.Now.ToString("yyyy-MM-dd")));
                var progress = new Progress<double>(p => Progress = (float)p);
                await Task.Run(() =>
                {
                    var made = ProjectFolder.Create(target, new Project { Name = System.IO.Path.GetFileName(target) });
                    started = target;
                    Copy(scanFolder, made.ScanFolder(scan.Id));
                    made.Save(made.Load().Apply(Import.Run(made, scan.Id, progress)));
                });
                return Open(target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException)
            {
                // Only the copy that was just made. The scan itself is untouched.
                if (started != null && Directory.Exists(started))
                    try
                    {
                        Directory.Delete(started, true);
                    }
                    catch (IOException)
                    {
                    }
                ui.Say(e is NewerFormatException ? "studio.open.newer" : "studio.import.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        /// A scan that a phone has sent becomes rooms and furniture beside what is there already.
        async void Take(string scan)
        {
            var (into, from) = (server!, folder!);
            Busy ??= "studio.importing";
            try
            {
                var progress = new Progress<double>(p => Progress = (float)p);
                var edit = await Task.Run(() => Import.Run(from, scan, progress));
                if (into == server)
                {
                    into.Shared.Edit(edit);
                    Draw();
                    Rig.Frame(shown);
                }
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is NewerFormatException)
            {
                ui.Say("studio.import.failed");
            }
            finally
            {
                Busy = null;
            }
        }

        static string Free(string path)
        {
            var free = path;
            for (var i = 2; Directory.Exists(free); i++)
                free = $"{path} {i}";
            return free;
        }

        /// Only what belongs to a scan.
        static void Copy(string from, string to)
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var name = file.Substring(from.TrimEnd('/', '\\').Length + 1).Replace('\\', '/');
                if (!Rules.IsScanFile(name) || name == "scan.json")
                    continue;
                var target = System.IO.Path.Combine(to, name);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            File.Copy(System.IO.Path.Combine(from, "scan.json"), System.IO.Path.Combine(to, "scan.json"));
        }

        void Tell(Notice notice)
        {
            if (notice.Kind == NoticeKind.ScanArrived)
                Take(notice.Id!);
            else
                ui.Say(notice.Kind switch
                {
                    NoticeKind.Overwritten => "notice.overwritten",
                    NoticeKind.Refused => "notice.refused",
                    NoticeKind.HoldLost => "notice.held",
                    NoticeKind.ScanRefused => "studio.import.failed",
                    _ => "notice.storage",
                });
        }

        // Changes

        public void Select(Selection? selection)
        {
            Commit();
            Selected = selection;
        }

        public Furniture? SelectedFurniture => Selected == null || Selected.IsSurface ? null : shown.Furniture.FirstOrDefault(f => f.Id == Selected.Id);

        /// The lamp itself, or the one in the selected piece.
        public Core.Light? SelectedLight => Selected == null || Selected.IsSurface ? null : shown.Lights.FirstOrDefault(l => l.Id == Selected.Id || l.Furniture == Selected.Id);

        public Room? SelectedRoom => Selected is { IsSurface: true } ? shown.Rooms.FirstOrDefault(r => r.Id == Selected.Id) : null;

        public GameObject? SelectedObject => Selected == null ? null : Selected.IsSurface ? view.Find(Selected.Id, Selected.Area, Selected.Wall) : view.Find(Selected.Id);

        T Saved<T>(string id, IEnumerable<T> parts) where T : Part => parts.First(p => p.Id == id);

        /// Shows a change while the user is still moving something. Commit makes it one step.
        public void Preview(Func<Project, Edit?> change)
        {
            var edit = change(server!.Shared.Project);
            if (edit != null && server.Shared.Project.Furniture.FirstOrDefault(f => f.Id == edit.Changes[0].Either.Id) is { } held)
            {
                if (!server.Shared.Hold(held.Id))
                {
                    pending = null;
                    ui.Say("notice.held");
                    return;
                }
                if (edit.Changes[0].After is Furniture now)
                    server.Shared.Drag(new Drag { Part = now.Id, Position = now.Position, Rotation = now.Rotation, Size = now.Size });
            }
            pending = edit;
        }

        public void Commit()
        {
            if (pending == null || server == null)
                return;
            var edit = pending;
            pending = null;
            Apply(edit);
            foreach (var piece in edit.Changes.Select(c => c.Either).OfType<Furniture>())
                server.Shared.Release(piece.Id);
        }

        public void Cancel()
        {
            if (pending == null)
                return;
            foreach (var piece in pending.Changes.Select(c => c.Either).OfType<Furniture>())
                server!.Shared.Release(piece.Id);
            pending = null;
        }

        public void Do(Func<Project, Edit?> change)
        {
            Commit();
            if (change(server!.Shared.Project) is { } edit)
                Apply(edit);
        }

        void Apply(Edit edit)
        {
            try
            {
                if (!server!.Shared.Edit(edit))
                    ui.Say("notice.held");
            }
            catch (FormatException)
            {
                ui.Say("notice.refused");
            }
            Draw();
        }

        /// The same change to the newest version of a piece.
        public Func<Project, Edit?> Piece(string id, Func<Furniture, Furniture> change) => project =>
        {
            var before = Saved(id, project.Furniture);
            var after = change(before);
            return after == before ? null : Arranging.Replace(project, before, after);
        };

        public Func<Project, Edit?> Lamp(string id, Func<Core.Light, Core.Light> change) => project =>
        {
            var before = Saved(id, project.Lights);
            return Edit.Of(Change.Replace(before, change(before)));
        };

        public Func<Project, Edit?> Day(Func<Daylight, Daylight> change) => project => Edit.Of(Change.Replace(project.Daylight, change(project.Daylight)));

        public void Undo()
        {
            Cancel();
            server?.Shared.Undo();
        }

        public void Redo()
        {
            Cancel();
            server?.Shared.Redo();
        }

        public void Delete()
        {
            if (SelectedFurniture is { } piece)
                Do(p => Arranging.Delete(p, Saved(piece.Id, p.Furniture)));
            else if (SelectedLight is { } lamp)
                Do(p => Edit.Of(Change.Delete(Saved(lamp.Id, p.Lights))));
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

        /// Hangs in the middle of what the camera looks at.
        public void AddLamp()
        {
            var room = shown.Rooms.FirstOrDefault(r => r.Id == Selected?.Id) ?? Rig.RoomInView(shown);
            if (room == null)
                return;
            var middle = new Vec3(room.Floor.Average(c => c.X), room.Level + room.Height - 0.4, room.Floor.Average(c => c.Y));
            var lamp = new Core.Light { Id = Part.NewId(), Position = middle, Lumen = 1100 };
            Do(_ => Edit.Of(Change.Add(lamp)));
            Select(new Selection(lamp.Id));
        }

        public void Paint(PaintArea area, string color)
        {
            if (Selected is { IsSurface: true } s)
                Do(p => Arranging.Paint(p, Saved(s.Id, p.Rooms), area, s.Wall, color));
        }
    }
}

namespace System.Runtime.CompilerServices
{
    /// Lets Unity compile records.
    static class IsExternalInit { }
}
