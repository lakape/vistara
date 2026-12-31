using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Agent;
using Vistara.Core.Sync;

namespace Vistara.Studio
{
    public enum StudioView { Plan, Overview, Walk }

    /// The Studio: holds the projects, and the other devices connect to it.
    public sealed class StudioApp : Workbench
    {
        Interface ui = null!;
        ProjectFolder? folder;
        StudioServer? server;
        PhotoScan? photos;
        /// Scans that wait until nothing else is going on.
        readonly Queue<string> arrived = new Queue<string>();
        FileDrop drop = null!;
        OwnHeadset? headset;

        public Rig Rig { get; private set; } = null!;
        public PlanTable Table { get; private set; } = null!;
        public StudioServer? Server => server;
        public string Path => folder?.Path ?? "";
        public bool CanCancel => photos != null || IsLoadingLink || loadingParts != null;
        /// How the last photos went, until the user has read it.
        public PhotoReport? Report { get; set; }
        protected override SharedProject? Shared => server?.Shared;
        protected override ProjectFolder? Folder => folder;
        protected override void Say(string key) => ui.Say(key);
        protected override Room? RoomInView() => Rig.RoomInView();
        public override bool IsInside => Rig.Walks;
        protected override void Opened()
        {
            Rig.Frame(Project);
            if (Project.Plans.Count > 0 && Project.Rooms.Count == 0)
            {
                Show(StudioView.Plan);
                Table.Tool = PlanTool.Scale;
            }
        }
        protected override void LookAt(Vector3 place) => Rig.LookAt(place);
        /// The size of a picture says nothing about what it shows.
        protected override double MostScale => Table.IsOn && Table.IsEmpty ? 100 : base.MostScale;

        /// Each plan has its own scale. In the overview it is that of the whole home.
        protected override Edit Scaling(Project project, double by) =>
            Table.IsOn && Levels.Count > 1 ? Arranging.Scale(Storeys.Only(project, s => s == Table.Storey), by, Table.Level) : base.Scaling(project, by);

        protected override void Scaled(float by)
        {
            Rig.Scale(by);
            if (!Table.IsOn)
                return;
            if (Levels.Count > 1)
            {
                Tape.Restart();
                Rig.Raise(Table.Paper);
            }
            if (Table.IsEmpty)
                Table.Tool = Levels.Count > 1 ? PlanTool.Move : PlanTool.Room;
        }

        /// The highest one that is shown from outside. It stays while the user walks or draws.
        double top = double.MaxValue;

        /// The one on the plan, the highest one in the overview, or the one the user walks on.
        public override int Storey
        {
            get => Table.IsOn ? Table.Storey : Storeys.At(Levels, Rig.Walks ? Rig.Spot.y : top);
            set
            {
                if (value == Storey)
                    return;
                if (Table.IsOn)
                {
                    Table.Storey = value;
                    Rig.Raise(Table.Paper);
                    if (Table.Tool == PlanTool.Move && Table.Plan == null)
                        Table.Tool = PlanTool.Change;
                }
                else if (!Rig.Walks)
                {
                    top = value == Levels.Count - 1 ? double.MaxValue : Levels[value];
                    Highest = value == Levels.Count - 1 ? (int?)null : value;
                }
                else if (RoomOn(value, Rig.Spot) is { } room)
                    Rig.StandIn(room);
            }
        }

        public StudioView View => Table.IsOn ? StudioView.Plan : Rig.Walks ? StudioView.Walk : StudioView.Overview;

        public void Show(StudioView next)
        {
            if (next == View || (next == StudioView.Plan && Levels.Count == 0))
                return;
            Select(null);
            var (from, storey) = (View, Storey);
            Highest = null;
            if (from == StudioView.Plan || next == StudioView.Plan)
            {
                Measure(false);
                if (next == StudioView.Plan)
                    Table.Storey = storey;
                Table.IsOn = next == StudioView.Plan;
                view.gameObject.SetActive(!Table.IsOn);
                if (Table.IsOn)
                    Rig.Lay(Table.Paper);
                else
                    Rig.Frame(Project);
            }
            Rig.Walk(next == StudioView.Walk);
            // Where the user has just been must not be hidden.
            if (storey > Storeys.At(Levels, top))
                top = storey == Levels.Count - 1 ? double.MaxValue : Levels[storey];
            if (next == StudioView.Overview)
                Highest = Storey == Levels.Count - 1 ? (int?)null : Storey;
            else if (Rig.Walks && from == StudioView.Plan)
                // To the storey that was on the table.
                Storey = storey;
        }

        public override void Undo()
        {
            if (!Table.IsOn || !Table.StepBack())
                base.Undo();
        }

        public override void Delete()
        {
            if (Table.IsOn)
                Table.Delete();
            else
                base.Delete();
        }

        // The assistant

        /// Null if it is switched off.
        public AgentDoor? Assistant { get; private set; }

        /// It stays like this until the user changes it.
        public void LetAssistant(bool isOn)
        {
            if (isOn == (Assistant != null))
                return;
            if (!IsPrivate)
                PlayerPrefs.SetInt("assistant", isOn ? 1 : 0);
            Assistant?.Dispose();
            Assistant = null;
            if (isOn)
                try
                {
                    Assistant = new AgentDoor(this, assets, main, IsPrivate ? System.IO.Path.Combine(Application.temporaryCachePath, "identity") : Keys, IsPrivate ? McpServer.DefaultPort + 100 : McpServer.DefaultPort);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Net.HttpListenerException || e is System.Net.Sockets.SocketException)
                {
                    ui.Say("assistant.failed");
                }
        }

        /// The last message to the user.
        public string? Said { get => ui.Said; set => ui.Said = value; }

        /// A step that the user did not make. What the user is moving stays in the hand, and new rooms come into the picture.
        public bool Assist(Func<SharedProject, bool> step)
        {
            if (server == null)
                return false;
            var rooms = Project.Rooms.Count;
            var worked = step(server.Shared);
            Draw();
            if (worked && Project.Rooms.Count != rooms)
            {
                if (View == StudioView.Overview)
                    Rig.Frame(Project);
                else if (Table.IsOn && Table.Plan == null)
                    Rig.Lay(Table.Paper);
            }
            return worked;
        }

        /// A new home with nothing in it.
        public bool Create(string name)
        {
            var isKnown = System.IO.Path.GetInvalidFileNameChars();
            var clean = new string(name.Select(c => isKnown.Contains(c) || c == '/' || c == '\\' ? ' ' : c).ToArray()).Trim(' ', '.');
            if (clean == "" || clean.Length > 80)
                clean = DateTime.Now.ToString("yyyy-MM-dd");
            try
            {
                var target = Free(System.IO.Path.Combine(Projects, clean));
                ProjectFolder.Create(target, new Project { Name = System.IO.Path.GetFileName(target) });
                return Open(target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                ui.Say("studio.open.failed");
                return false;
            }
        }

        public bool IsInHeadset => headset != null;

        /// Walks through the project with a headset that is connected to this computer.
        public void ToHeadset()
        {
            if (server == null || headset != null)
                return;
            try
            {
                headset = new OwnHeadset(server);
                Rest(true);
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is System.ComponentModel.Win32Exception)
            {
                ui.Say("studio.vr.failed");
            }
        }

        /// The graphics card draws for the headset then. 15 pictures a second are enough to follow along.
        static void Rest(bool rests) => (QualitySettings.vSyncCount, Application.targetFrameRate) = rests ? (0, 15) : (1, -1);

        public void Drop(string[] paths) => ui.Drop(paths);

        /// A key of the texts.
        public void Tell(string key) => ui.Say(key);

        /// For tests: no port in the network, an own folder for the keys, and nothing in the documents of the user.
        public static bool IsPrivate { get; set; }
        static string Keys => System.IO.Path.Combine(Application.persistentDataPath, "identity");
        public static string Projects => IsPrivate ? System.IO.Path.Combine(Application.temporaryCachePath, "projects") : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Vistara");

        internal LeftOver Left { get; private set; } = null!;

        System.Threading.SynchronizationContext main = null!;

        void Awake()
        {
            main = System.Threading.SynchronizationContext.Current;
            Begin();
            FromWebP = PhotoScan.FromWebP;
            Rig = Rig.Create(this);
            Table = new PlanTable(this, assets);
            Left = new LeftOver(this, assets);
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.rootVisualElement.styleSheets.Add(style);
            ui = new Interface(this, document.rootVisualElement);
            gameObject.AddComponent<Hands>().Begin(this, ui, assets);
            if (!IsPrivate && PlayerPrefs.GetInt("assistant", 0) != 0)
                LetAssistant(true);
            drop = new FileDrop();


            // Vistara <folder of a project>
            if (!Application.isEditor && Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(IsProject) is { } path)
                Open(path);
        }

        void OnDestroy()
        {
            headset?.Dispose();
            Assistant?.Dispose();
            drop.Dispose();
            StopPhotos();
            End();
        }

        void Update()
        {
            if (photos != null)
                (Busy, Progress) = ("photos.step." + photos.Step, photos.Done);
            if (server != null)
            {
                while (server.Notices.TryTake(out var notice))
                    if (notice.Kind == NoticeKind.ScanArrived)
                        arrived.Enqueue(notice.Id!);
                    else
                        Tell(notice);
                Draw();
                if (Busy == null && arrived.Count > 0)
                    Take(arrived.Dequeue());
            }
            if (headset is { HasEnded: true })
            {
                if (headset.HasFailed)
                    ui.Say(headset.FoundNone ? "studio.vr.none" : "studio.vr.failed");
                headset.Dispose();
                headset = null;
                Rest(false);
            }
            Drop(drop.Take());
            ui.Update();
        }

        void LateUpdate()
        {
            Table.Update(Rig.Camera);
            Left.Update(folder, Missing.IsOn || (SelectedFurniture is { } chosen && CanCut(chosen)));
            DrawSigns(Rig.Camera, !Table.IsOn && !ShowsReal);
        }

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
                foreach (var scan in Unfinished(next))
                    arrived.Enqueue(scan);
                Draw();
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
            if (Table.IsOn)
                Show(StudioView.Overview);
            End();
        }

        void End()
        {
            arrived.Clear();
            if (server != null)
                StopPhotos();
            StopShapes();
            AnswerTools(false);
            server?.Dispose();
            (server, folder, ShowsReal) = (null, null, false);
            Draw();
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
                    // Photos become rooms once the project is open, like those a phone sends.
                    if (!Import.IsOnlyPhotos(scan))
                        made.Save(made.Load().Apply(Rooms(made, scan.Id, progress)));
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

        /// The folder of the scan that a folder of photos becomes, which nobody else uses. Null if it does not work, and the user knows why.
        async Task<string?> Rebuild(string folder, bool isOutside = false)
        {
            if (Busy != null)
                return null;
            if (!(PhotoScan.Program is { } program))
            {
                ui.Say("photos.no_program");
                return null;
            }
            if (!await HasTools())
                return null;
            string scan;
            PhotoReport? report = null;
            (Busy, Progress) = ("photos.step.photos", 0);
            try
            {
                scan = PhotoScan.Workplace(folder);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(scan)!);
                // It is there already if only the import did not work.
                if (!IsScan(scan))
                {
                    photos = new PhotoScan(program, folder, scan);
                    report = await photos.End();
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)
            {
                ui.Say("photos.failed.internal");
                return null;
            }
            finally
            {
                (photos, Busy) = (null, null);
            }
            if (report?.Failed == "cancelled")
                ui.Say("photos.cancelled");
            else
            {
                if (report != null && isOutside)
                    report.Advice = report.Advice.Where(a => a != "ceiling").ToArray();
                Report = report;
            }
            // The app can be closed by now.
            return this == null || report?.Failed != null ? null : scan;
        }

        // The 3D model of a piece from a photo

        readonly HashSet<string> shaping = new HashSet<string>();
        readonly System.Threading.SemaphoreSlim shaper = new System.Threading.SemaphoreSlim(1);
        System.Threading.CancellationTokenSource shapes = new System.Threading.CancellationTokenSource();

        /// Changes with every piece that starts or ends.
        public int Shaped { get; private set; }
        public bool IsShaping(string id) => shaping.Contains(id);

        /// What is flat in reality, like a picture on the wall, is right as it is.
        static bool IsSolid(Vec3 size) => Math.Min(size.X, Math.Min(size.Y, size.Z)) >= 0.08;

        /// How far the photos are, in words. Null while there are none.
        public string? About => photos?.About;

        protected override void CutOutAdded(Furniture piece)
        {
            if (Shapes.IsReady && IsSolid(piece.Size))
                _ = Shape(piece.Id);
        }

        /// Works out the 3D model of a piece while the user goes on, then puts it in the place of the outline. Loads the network if it is not there yet.
        public async Task<bool> Shape(string id)
        {
            var (into, from, cancel) = (server, folder, shapes.Token);
            if (into == null || from == null || !Shapes.IsPossible || (!Shapes.IsReady && !await LoadShapes()) || into != server || !shaping.Add(id))
                return false;
            Shaped++;
            try
            {
                // One of them needs all the cores.
                await shaper.WaitAsync(cancel);
                byte[]? glb;
                string? failed;
                try
                {
                    if (!(Project.Furniture.FirstOrDefault(f => f.Id == id) is { Photo: { } photo } piece))
                        return false;
                    (glb, failed) = await Shapes.Make(from.Asset(photo), piece.Size, cancel);
                }
                finally
                {
                    shaper.Release();
                }
                if (into != server)
                    return false;
                if (glb == null)
                {
                    Say(failed == "internal" ? "shape.failed.internal" : "photos.failed." + failed);
                    return false;
                }
                var (asset, _) = await KeepModel(glb);
                if (into != server || Project.Furniture.All(f => f.Id != id))
                    return false;
                Do(Piece(id, f => f with { Model = asset }));
                Say("shape.done");
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                Say("shape.failed.internal");
                return false;
            }
            finally
            {
                shaping.Remove(id);
                Shaped++;
            }
        }

        Task<bool> LoadShapes() => Busy != null ? Task.FromResult(false) : LoadParts("shape.loading", Shapes.Load);

        /// Files that the user has agreed to load.
        async Task<bool> LoadParts(string busy, Func<Action<float>, System.Threading.CancellationToken, Task> load)
        {
            var before = Busy;
            (Busy, Progress) = (busy, 0);
            using var stop = loadingParts = new System.Threading.CancellationTokenSource();
            try
            {
                await load(p => Progress = p, stop.Token);
                return this != null;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException || e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is System.Net.WebException)
            {
                Say("shape.failed.load");
                return false;
            }
            finally
            {
                (Busy, loadingParts) = (before, null);
            }
        }

        System.Threading.CancellationTokenSource? loadingParts;

        // What rooms from photos need

        TaskCompletionSource<bool>? asked;

        /// The user has to say whether the Studio may load it.
        public bool AsksForTools => asked != null;

        public void AnswerTools(bool load)
        {
            var answered = asked;
            asked = null;
            answered?.TrySetResult(load);
        }

        async Task<bool> HasTools()
        {
            if (PhotoTools.IsReady)
                return true;
            AnswerTools(false);
            asked = new TaskCompletionSource<bool>();
            return await asked.Task && this != null && await LoadParts("photos.tools.loading", PhotoTools.Load);
        }

        void StopShapes()
        {
            shapes.Cancel();
            shapes = new System.Threading.CancellationTokenSource();
        }

        /// A new project from ordinary photos. They stay as they are.
        public async Task<bool> FromPhotos(string folder)
        {
            if (!(await Rebuild(folder) is { } scan) || !await New(scan))
                return false;
            // The project has its own copy.
            await Task.Run(() => Directory.Delete(scan, true));
            return true;
        }

        // The scan as it really looks

        (ProjectFolder? Folder, int Rooms, IReadOnlyList<string> Scans) looks = (null, 0, Array.Empty<string>());

        /// The scans of the open home that have photos.
        IReadOnlyList<string> Looks
        {
            get
            {
                if (folder == null)
                    return Array.Empty<string>();
                if (looks.Folder != folder || looks.Rooms != Project.Rooms.Count)
                    looks = (folder, Project.Rooms.Count, RealLook.Scans(folder, Project));
                return looks.Scans;
            }
        }

        public bool CanShowReal => Looks.Count > 0;
        public bool ShowsReal { get => Rig.ShowsScan; private set => Rig.ShowsScan = value; }

        /// The first time it has to be made, which takes about a minute for a room.
        public async Task ShowReal(bool isOn)
        {
            if (ShowsReal == isOn || Busy != null || !(folder is { } from) || server == null)
                return;
            Cancel();
            Select(null);
            if (!isOn)
            {
                ShowsReal = false;
                view.HideReal();
                return;
            }
            var (into, home, scans) = (server, Project, Looks);
            (Busy, Progress) = ("real.making", 0);
            try
            {
                var progress = new Progress<double>(p => Progress = (float)p);
                var models = await Task.Run(() => scans.SelectMany(scan =>
                {
                    if (RealLook.Models(from, scan) == null)
                        WithSurface(from, scan, progress, (surface, rest) =>
                        {
                            RealLook.Make(from, scan, Jpeg, rest, surface: surface);
                            return true;
                        });
                    var (scale, lift) = RealLook.Moved(from, scan, home);
                    return RealLook.Models(from, scan)!.Select(m => (m, (float)scale, (float)lift));
                }).ToArray());
                if (into != server)
                    return;
                var isThere = await view.ShowReal(models);
                if (into != server)
                    return;
                ShowsReal = isThere;
                if (!isThere)
                    ui.Say("real.failed");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException)
            {
                if (into == server)
                    ui.Say("real.failed");
            }
            finally
            {
                Busy = null;
            }
        }

        /// The house from outside, from the photos of a drone or from a scan of them. It takes the place of the one before.
        public async Task<bool> OutsideFrom(string photosOrScan)
        {
            var (into, from) = (server, folder);
            if (into == null || from == null || Busy != null)
                return false;
            var isScan = IsScan(photosOrScan);
            if (!((isScan ? photosOrScan : await Rebuild(photosOrScan, true)) is { } scan) || into != server)
                return false;
            (Busy, Progress) = ("outside.importing", 0);
            try
            {
                var progress = new Progress<double>(p => Progress = (float)p);
                var home = Project;
                var edit = await Task.Run(() =>
                {
                    var id = ProjectFolder.ReadScan(scan).Id;
                    var kept = from.ScanFolder(id);
                    if (!IsScan(kept))
                        Copy(scan, kept);
                    return OutsideImport.Run(from, home, id, Jpeg, progress);
                });
                if (into != server)
                    return false;
                if (Outside is { } before)
                    edit = Edit.Of(edit.Changes.Prepend(Change.Delete(before)).ToArray());
                if (!into.Shared.Edit(edit))
                {
                    ui.Say("notice.held");
                    return false;
                }
                Draw();
                ChooseOutside();
                Rig.Frame(Project);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException)
            {
                ui.Say("outside.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
            if (!isScan)
                await Task.Run(() => Directory.Delete(scan, true));
            return true;
        }

        /// A picture of the outside is so large that a png would take as much as all the rest of the project.
        static byte[] Jpeg(int width, int height, byte[] rgb)
        {
            var row = width * 3;
            var turned = new byte[rgb.Length];
            for (var y = 0; y < height; y++)
                Buffer.BlockCopy(rgb, y * row, turned, (height - 1 - y) * row, row);
            return ImageConversion.EncodeArrayToJPG(turned, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8_SRGB, (uint)width, (uint)height, (uint)row, 88);
        }

        /// One page of a drawing, as the user looks at it before it is used.
        public sealed class Sheet
        {
            public string File = "";
            public int Page, Pages;
            public double Metres;
            public bool Exact;
            public byte[] Png = Array.Empty<byte>();
            public Texture2D Look = null!;
            /// For a storey below the home, not above it.
            public bool Below;
        }

        /// While the user chooses a page.
        public Sheet? Shown { get; private set; }

        /// A new project with a floor plan below it, to draw the rooms over it. In an open project it becomes another storey.
        /// Of a file with several pages the user chooses one.
        public async Task<bool> FromPlan(string file, int page = 1, bool below = false)
        {
            if (file.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase))
                return !IsOpen && await FromIfc(file);
            if (!file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                return IsOpen ? AddStorey(file, below) : FromPicture(file);
            if (Busy != null)
                return false;
            if (!(PhotoScan.Program is { } program))
            {
                ui.Say("photos.no_program");
                return false;
            }
            (Busy, Progress) = ("plan.reading", -1);
            var drawn = System.IO.Path.Combine(Application.temporaryCachePath, Part.NewId() + ".png");
            try
            {
                var (failed, pages, metres, exact) = await PhotoScan.DrawPlan(program, file, drawn, page);
                if (this == null)
                    return false;
                if (failed != null)
                {
                    ui.Say("photos.failed." + failed);
                    return false;
                }
                var bytes = File.ReadAllBytes(drawn);
                CloseSheet();
                var sheet = new Sheet { File = file, Page = page, Pages = pages, Metres = metres, Exact = exact, Png = bytes, Look = Read(bytes), Below = below };
                Shown = sheet;
                return pages > 1 || UseSheet();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is System.ComponentModel.Win32Exception)
            {
                ui.Say("plan.failed");
                return false;
            }
            finally
            {
                Busy = null;
                File.Delete(drawn);
            }
        }

        /// A larger file is not a home.
        const long MostIfc = 256L << 20;

        /// A new project with the rooms, doors and windows of an IFC file.
        public async Task<bool> FromIfc(string file, string? into = null)
        {
            if (Busy != null)
                return false;
            (Busy, Progress) = ("ifc.reading", -1);
            try
            {
                var target = into ?? Free(System.IO.Path.Combine(Projects, System.IO.Path.GetFileNameWithoutExtension(file).Trim()));
                var skipped = await Task.Run(() =>
                {
                    if (new FileInfo(file).Length > MostIfc)
                        throw new FormatException("Too big.");
                    var home = new IfcHome(File.ReadAllText(file));
                    if (home.Project.Rooms.Count > 0)
                        ProjectFolder.Create(target, home.Project with { Name = System.IO.Path.GetFileName(target) });
                    return home.Project.Rooms.Count > 0 ? home.Skipped : -1;
                });
                if (skipped < 0)
                    ui.Say("ifc.no_rooms");
                // The app can be closed by now.
                if (this == null || skipped < 0 || !Open(target))
                    return false;
                if (skipped > 0)
                    ui.Say("ifc.skipped");
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is ArgumentException)
            {
                ui.Say("ifc.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        public void CloseSheet()
        {
            if (Shown != null)
                Destroy(Shown.Look);
            Shown = null;
        }

        public bool UseSheet()
        {
            var sheet = Shown!;
            CloseSheet();
            if (!(IsOpen ? AddStorey(sheet.File, sheet.Below, sheet.Png, sheet.Metres) : FromPicture(sheet.File, null, sheet.Png, sheet.Metres)))
                return false;
            if (sheet.Exact)
            {
                Table.Tool = Levels.Count > 1 ? PlanTool.Move : PlanTool.Room;
                ui.Say("plan.scaled");
            }
            return true;
        }

        /// Another plan on top of the home or below it. It lies in the middle of the plan beside it, and the user moves it to where it belongs.
        bool AddStorey(string file, bool below, byte[]? drawn = null, double metres = 0)
        {
            try
            {
                var bytes = drawn ?? ReadPicture(file);
                var picture = Read(bytes);
                var (width, height) = (picture.width, picture.height);
                Destroy(picture);
                Show(StudioView.Plan);
                Storey = below ? 0 : Levels.Count - 1;
                var beside = Table.Paper;
                if (metres <= 0 && beside.Image != "")
                {
                    // Plans of one home are mostly drawn and copied in the same scale.
                    var other = Picture(beside.Image);
                    metres = width * beside.Size.X / other.width;
                    Destroy(other);
                }
                if (metres < 3 || metres > 120)
                    metres = 15.0 * width / Math.Max(width, height);
                var size = new Vec2(metres, metres * height / width);
                var plan = new Plan
                {
                    Id = Part.NewId(),
                    Image = folder!.AddAsset(new MemoryStream(bytes), TypeOf(bytes)),
                    Size = size,
                    Corner = new Vec2(beside.Corner.X + (beside.Size.X - size.X) / 2, beside.Corner.Y + (beside.Size.Y - size.Y) / 2),
                    Level = below ? Storeys.Below(Project) : Storeys.Above(Project),
                };
                Do(_ => Edit.Of(Change.Add(plan)));
                Storey = Storeys.At(Levels, plan.Level);
                Rig.Lay(Table.Paper);
                Table.Tool = PlanTool.Scale;
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is ArgumentException)
            {
                ui.Say("plan.failed");
                return false;
            }
        }

        /// The picture of a storey where nothing is drawn yet.
        public void DeleteStorey()
        {
            if (!(Table.Plan is { } plan) || !Table.IsEmpty || Levels.Count < 2)
                return;
            Do(p => p.Plans.FirstOrDefault(o => o.Id == plan.Id) is { } now ? Edit.Of(Change.Delete(now)) : null);
            Rig.Lay(Table.Paper);
        }

        /// Metres is the width of the picture, or 0 if nobody knows it.
        public bool FromPicture(string file, string? into = null, byte[]? drawn = null, double metres = 0)
        {
            try
            {
                var bytes = drawn ?? ReadPicture(file);
                var picture = Read(bytes);
                // Without a scale this is about right for a flat.
                var by = metres > 0 ? metres / picture.width : 15.0 / Math.Max(picture.width, picture.height);
                var size = new Vec2(picture.width * by, picture.height * by);
                Destroy(picture);
                var target = into ?? Free(System.IO.Path.Combine(Projects, System.IO.Path.GetFileNameWithoutExtension(file).Trim()));
                var name = System.IO.Path.GetFileName(target);
                var made = ProjectFolder.Create(target, new Project { Name = name });
                var image = made.AddAsset(new MemoryStream(bytes), TypeOf(bytes));
                made.Save(made.Load().Apply(Edit.Of(Change.Add(new Plan { Id = Part.NewId(), Image = image, Size = size }))));
                return Open(target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is ArgumentException)
            {
                ui.Say("plan.failed");
                return false;
            }
        }

        /// A photo of a plan often lies on its side. Only before anything is drawn over it.
        public void TurnPlan()
        {
            if (!Table.IsEmpty || !(Table.Plan is { } plan))
                return;
            var picture = Picture(plan.Image);
            var (from, to) = (picture.GetPixels32(), new Color32[picture.width * picture.height]);
            // A quarter to the right. Rows start at the bottom.
            for (var y = 0; y < picture.height; y++)
                for (var x = 0; x < picture.width; x++)
                    to[(picture.width - 1 - x) * picture.height + y] = from[y * picture.width + x];
            var turned = new Texture2D(picture.height, picture.width, TextureFormat.RGB24, false);
            turned.SetPixels32(to);
            var image = folder!.AddAsset(new MemoryStream(turned.EncodeToPNG()), "png");
            Destroy(picture);
            Destroy(turned);
            var after = plan with { Image = image, Size = new Vec2(plan.Size.Y, plan.Size.X) };
            Do(_ => Edit.Of(Change.Replace(plan, after)));
            Tape.Restart();
            Rig.Lay(after);
        }

        /// White paper if the file is not there or cannot be read.
        public Texture2D Picture(string asset)
        {
            try
            {
                return Read(File.ReadAllBytes(folder!.Asset(asset)));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                return new Texture2D(1, 1);
            }
        }

        public void StopPhotos()
        {
            photos?.Cancel();
            StopLink();
            loadingParts?.Cancel();
        }

        /// The surface is built finer first, where the phone has measured depth.
        static Edit Rooms(ProjectFolder from, string scan, IProgress<double> progress) =>
            WithSurface(from, scan, progress, (surface, rest) => Import.Run(from, scan, rest, surface: surface));

        static T WithSurface<T>(ProjectFolder from, string scan, IProgress<double> progress, Func<string?, IProgress<double>, T> work)
        {
            const double first = 0.2;
            var surface = Import.CanBeFiner(from.LoadScan(scan)) ? PhotoScan.FinerSurface(from.ScanFolder(scan), from.Cache, p => progress.Report(p * first)) : null;
            var before = surface == null ? 0 : first;
            try
            {
                return work(surface, new After(progress, before));
            }
            finally
            {
                if (surface != null)
                    File.Delete(surface);
            }
        }

        /// The user has marked where a piece is that the scan did not recognise.
        public bool CanCut(Furniture piece) => piece.Source == FurnitureSource.Scanned && piece.Model == null && piece.Stairs == null && folder != null && Import.Surfaces(folder).Count > 0;

        /// Gives a marked piece the shape and the colours that the scan has there.
        public async Task<bool> Cut(string id)
        {
            if (Busy != null || server == null)
                return false;
            Commit();
            var (into, from, project) = (server, folder!, Project);
            (Busy, Progress) = ("pieces.cutting", 0);
            try
            {
                var progress = new Progress<double>(p => Progress = (float)p);
                var edit = await Task.Run(() => Import.Surfaces(from).Select(s => WithSurface(from, s, progress, (surface, rest) => Import.Cut(from, s, project, id, rest, surface: surface))).FirstOrDefault(e => e != null));
                if (into != server)
                    return false;
                if (edit == null)
                {
                    ui.Say("pieces.cut.nothing");
                    return false;
                }
                Do(_ => edit);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException)
            {
                ui.Say("pieces.cut.nothing");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        /// Progress of the rest, once a share of the work is done.
        sealed class After : IProgress<double>
        {
            readonly IProgress<double> whole;
            readonly double before;

            public After(IProgress<double> whole, double before) => (this.whole, this.before) = (whole, before);

            public void Report(double value) => whole.Report(before + (1 - before) * value);
        }

        /// A scan that a phone has sent becomes rooms and furniture beside what is there already.
        async void Take(string scan)
        {
            var (into, from) = (server!, folder!);
            (Busy, Progress) = ("studio.importing", 0);
            try
            {
                if (await Task.Run(() => Import.IsOnlyPhotos(from.LoadScan(scan))))
                {
                    if (!await Build(from, scan))
                        return;
                    (scan, Busy, Progress) = (RoomsOf(scan), "studio.importing", 0);
                }
                var progress = new Progress<double>(p => Progress = (float)p);
                var edit = await Task.Run(() => Rooms(from, scan, progress));
                if (into == server)
                {
                    into.Shared.Edit(edit);
                    Draw();
                    Rig.Frame(Project);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException || e is System.ComponentModel.Win32Exception)
            {
                ui.Say("studio.import.failed");
            }
            finally
            {
                (photos, Busy) = (null, null);
            }
        }

        // Photos from a phone. They arrive as a scan without a surface, and become another one.

        static string RoomsOf(string photos) => photos + "-rooms";
        /// With this file, the same photos do not fail again each time the project is opened.
        static string Hopeless(ProjectFolder from, string photos) => System.IO.Path.Combine(from.Cache, "photos", photos + ".failed");

        /// Photos that were not finished when the project was closed.
        static string[] Unfinished(ProjectFolder from)
        {
            var scans = System.IO.Path.Combine(from.Path, "scans");
            if (!Directory.Exists(scans))
                return Array.Empty<string>();
            return Directory.GetDirectories(scans).Where(IsScan).Select(System.IO.Path.GetFileName)
                .Where(id => Rules.IsId(id) && !Directory.Exists(from.ScanFolder(id) + "-rooms") && !File.Exists(Hopeless(from, id)) && IsOnlyPhotos(from, id)).ToArray();
        }

        static bool IsOnlyPhotos(ProjectFolder from, string scan)
        {
            try
            {
                return Import.IsOnlyPhotos(from.LoadScan(scan));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException)
            {
                return false;
            }
        }

        /// False if there are no rooms. The user knows why by then.
        async Task<bool> Build(ProjectFolder from, string scan)
        {
            if (!(PhotoScan.Program is { } program))
            {
                ui.Say("photos.no_program");
                return false;
            }
            var work = System.IO.Path.Combine(from.Cache, "photos", RoomsOf(scan));
            if (!IsScan(work))
            {
                if (!await HasTools())
                {
                    if (this != null && from == folder)
                        ui.Say("photos.tools.waiting");
                    return false;
                }
                if (from != folder)
                    return false;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(work)!);
                var places = from.LoadScan(scan).Frames.Count > 0 ? from.ScanFolder(scan) : null;
                photos = new PhotoScan(program, System.IO.Path.Combine(from.ScanFolder(scan), "photos"), work, places);
                var report = await photos.End();
                photos = null;
                // The project can be closed by now. The next time it goes on from here.
                if (this == null || from != folder)
                    return false;
                if (report.Failed == "cancelled")
                    ui.Say("photos.cancelled");
                else
                    Report = report;
                if (PhotoReport.IsFinal(report.Failed))
                    File.WriteAllText(Hopeless(from, scan), report.Failed);
                if (report.Failed != null)
                    return false;
            }
            Directory.Move(work, from.ScanFolder(RoomsOf(scan)));
            return true;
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
    }
}
