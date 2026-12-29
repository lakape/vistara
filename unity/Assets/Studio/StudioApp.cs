using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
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
        FileDrop drop = null!;
        OwnHeadset? headset;

        public Rig Rig { get; private set; } = null!;
        public PlanTable Table { get; private set; } = null!;
        public StudioServer? Server => server;
        public string Path => folder?.Path ?? "";
        /// What takes a while, as a key of the texts. Null if nothing does.
        public string? Busy { get; private set; }
        /// From 0 to 1, or less than 0 if nobody knows.
        public float Progress { get; private set; }
        public bool CanCancel => photos != null;
        /// How the last photos went, until the user has read it.
        public PhotoReport? Report { get; set; }
        protected override SharedProject? Shared => server?.Shared;
        protected override ProjectFolder? Folder => folder;
        protected override void Say(string key) => ui.Say(key);
        protected override Room? RoomInView() => Rig.RoomInView();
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

        System.Threading.SynchronizationContext main = null!;

        void Awake()
        {
            main = System.Threading.SynchronizationContext.Current;
            Begin();
            Rig = Rig.Create(this);
            Table = new PlanTable(this, assets);
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.rootVisualElement.styleSheets.Add(style);
            ui = new Interface(this, document.rootVisualElement);
            gameObject.AddComponent<Hands>().Begin(this, ui, assets);
            if (!IsPrivate && PlayerPrefs.GetInt("assistant", 0) != 0)
                LetAssistant(true);
            drop = new FileDrop();

            var look = ScriptableObject.CreateInstance<VolumeProfile>();
            look.Add<Tonemapping>(true).mode.value = TonemappingMode.Neutral;
            var volume = new GameObject("Look").AddComponent<Volume>();
            (volume.isGlobal, volume.sharedProfile) = (true, look);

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
                        Take(notice.Id!);
                    else
                        Tell(notice);
                Draw();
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
            DrawSigns(Rig.Camera, !Table.IsOn);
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
            server?.Dispose();
            (server, folder) = (null, null);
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

        /// A new project from ordinary photos. They stay as they are.
        public async Task<bool> FromPhotos(string folder)
        {
            if (Busy != null)
                return false;
            if (!(PhotoScan.Program is { } program))
            {
                ui.Say("photos.no_program");
                return false;
            }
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
                return false;
            }
            finally
            {
                (photos, Busy) = (null, null);
            }
            if (report?.Failed == "cancelled")
                ui.Say("photos.cancelled");
            else
                Report = report;
            // The app can be closed by now.
            if (this == null || report?.Failed != null || !await New(scan))
                return false;
            // The project has its own copy.
            await Task.Run(() => Directory.Delete(scan, true));
            return true;
        }

        /// A larger picture does not fit onto every graphics card.
        const long MostPicture = 64L << 20;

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

        /// Covers the selected surface with a picture, for example of a wallpaper.
        public bool CoverWith(string file)
        {
            if (!(SelectedRoom is { } room) || folder == null)
                return false;
            try
            {
                var picture = Read(ReadPicture(file));
                // Small enough for a headset. Writing it again also leaves out where a photo was taken.
                var by = Mathf.Min(1, 1024f / Mathf.Max(picture.width, picture.height));
                var (width, height) = (Mathf.Max(1, (int)(picture.width * by)), Mathf.Max(1, (int)(picture.height * by)));
                var canvas = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(picture, canvas);
                var small = new Texture2D(width, height, TextureFormat.RGB24, false);
                var before = RenderTexture.active;
                RenderTexture.active = canvas;
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(canvas);
                var asset = folder.AddAsset(new MemoryStream(small.EncodeToJPG(90)), "jpg");
                Destroy(picture);
                Destroy(small);
                Do(Cover(Selected!.Area, _ => new Core.Material { Texture = asset, TextureSize = new Vec2(1, (double)height / width) }));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                ui.Say("photo_piece.failed");
                return false;
            }
        }

        static byte[] ReadPicture(string file) => new FileInfo(file).Length <= MostPicture ? File.ReadAllBytes(file) : throw new FormatException("Too big.");

        static string TypeOf(byte[] picture) => picture[0] == 0x89 ? "png" : "jpg";

        /// To show it before it is used. Null if it is not a picture.
        public static Texture2D? Look(string file)
        {
            try
            {
                return Read(ReadPicture(file));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                return null;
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

        static Texture2D Read(byte[] bytes)
        {
            var isPicture = bytes.Length > 4 && (bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G' || bytes[0] == 0xFF && bytes[1] == 0xD8);
            var picture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!isPicture || !picture.LoadImage(bytes))
            {
                Destroy(picture);
                throw new FormatException("Not a picture.");
            }
            (picture.wrapMode, picture.anisoLevel, picture.filterMode) = (TextureWrapMode.Clamp, 1, FilterMode.Trilinear);
            // A plan without a background is drawn on white paper.
            var pixels = picture.GetPixels32();
            if (pixels.Any(p => p.a < 255))
            {
                for (var i = 0; i < pixels.Length; i++)
                    pixels[i] = Color32.Lerp(new Color32(255, 255, 255, 255), new Color32(pixels[i].r, pixels[i].g, pixels[i].b, 255), pixels[i].a / 255f);
                picture.SetPixels32(pixels);
                picture.Apply();
            }
            return picture;
        }

        public void StopPhotos() => photos?.Cancel();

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
                    Rig.Frame(Project);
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

        /// More than this does not go to other devices.
        const long MostModel = 256L << 20;

        /// Puts the model of a file into the room in view, in its real size.
        public async Task<bool> Add(string file)
        {
            if (Busy != null || server == null)
                return false;
            var (into, to) = (server, folder!);
            (Busy, Progress) = ("furniture.adding", -1);
            try
            {
                if (new FileInfo(file).Length > MostModel)
                    throw new FormatException("Too big.");
                var bytes = await Task.Run(() => File.ReadAllBytes(file));
                if (into != server)
                    return false;
                var (light, isLighter) = await ModelLightener.Run(bytes);
                if (into != server || !await Put(light, new Furniture { Name = NameOf(file) }, into, to))
                    return false;
                if (isLighter)
                    ui.Say("furniture.lightened");
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                ui.Say("furniture.add.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        public static string NameOf(string file) => System.IO.Path.GetFileNameWithoutExtension(file).Replace('_', ' ').Trim();

        /// Puts a stand-in for a piece into the room in view: what the photo shows of it, in the size that the shop gives.
        public async Task<bool> AddPhoto(string file, string name, Vec3 size)
        {
            if (Busy != null || server == null)
                return false;
            var (into, to) = (server, folder!);
            (Busy, Progress) = ("photo_piece.adding", -1);
            try
            {
                var (glb, photo) = await CutOut(file, size, to);
                return into == server && await Put(glb, new Furniture { Name = name, Photo = photo, Size = size }, into, to);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                ui.Say("photo_piece.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        static async Task<(byte[] Glb, string Photo)> CutOut(string file, Vec3 size, ProjectFolder to)
        {
            var bytes = ReadPicture(file);
            var picture = Read(bytes);
            var (width, height, pixels) = (picture.width, picture.height, picture.GetPixels32());
            Destroy(picture);
            return await Task.Run(() =>
            {
                var rgb = new byte[pixels.Length * 3];
                for (var i = 0; i < pixels.Length; i++)
                {
                    // Rows start at the bottom.
                    var at = ((height - 1 - i / width) * width + i % width) * 3;
                    (rgb[at], rgb[at + 1], rgb[at + 2]) = (pixels[i].r, pixels[i].g, pixels[i].b);
                }
                var piece = new PhotoPiece(width, height, rgb);
                using var model = new MemoryStream();
                Glb.Write(model, piece.Mesh(size), piece.Png());
                return (model.ToArray(), to.AddAsset(new MemoryStream(bytes), TypeOf(bytes)));
            });
        }

        /// Null if another project is open by now.
        async Task<(string Asset, Vector3 Size)?> Keep(byte[] glb, StudioServer into, ProjectFolder to)
        {
            var kept = await view.Keep(glb, () => to.AddAsset(new MemoryStream(glb), "glb"));
            if (into != server)
                return null;
            if (!(kept is { } model) || !(model.Size.magnitude > 0 && model.Size.magnitude < 1e6f))
                throw new FormatException("There is nothing to see in this model.");
            return (model.Asset, Metres(model.Size));
        }

        static FormatException Gone => new FormatException("Another project is open now.");

        /// For a piece that somebody else puts into the room.
        public async Task<(string Asset, Vec3 Size)> KeepModel(byte[] glb)
        {
            var (into, to) = (server ?? throw Gone, folder!);
            var (light, _) = await ModelLightener.Run(glb);
            var (asset, size) = into == server ? await Keep(light, into, to) ?? throw Gone : throw Gone;
            return (asset, new Vec3(Math.Round(size.x, 4), Math.Round(size.y, 4), Math.Round(size.z, 4)));
        }

        public async Task<(string Asset, string Photo)> KeepPhoto(string file, Vec3 size)
        {
            var (into, to) = (server ?? throw Gone, folder!);
            var (glb, photo) = await CutOut(file, size, to);
            var (asset, _) = into == server ? await Keep(glb, into, to) ?? throw Gone : throw Gone;
            return (asset, photo);
        }

        /// Keeps the model and has the piece stand at a free place. Without a size it gets that of the model.
        async Task<bool> Put(byte[] glb, Furniture like, StudioServer into, ProjectFolder to)
        {
            if (!(await Keep(glb, into, to) is { } model))
                return false;
            var size = like.Size.X > 0 ? like.Size.SizeToUnity() : model.Size;
            var spot = RoomInView() is { } room ? RoomMesh.FreeSpot(room, size) : Vector3.zero;
            var real = new Vec3(Math.Round(size.x, 4), Math.Round(size.y, 4), Math.Round(size.z, 4));
            var piece = like with
            {
                Id = Part.NewId(),
                Source = FurnitureSource.Added,
                Model = model.Asset,
                Position = (spot + Vector3.up * (size.y / 2)).ToVistara(),
                Size = real,
                OriginalSize = real,
            };
            Do(_ => Edit.Of(Change.Add(piece)));
            Select(new Selection(piece.Id));
            return true;
        }

        /// glTF counts in metres, but many files are in centimetres or millimetres. No piece is 20 m long.
        static Vector3 Metres(Vector3 size)
        {
            var longest = Mathf.Max(size.x, size.y, size.z);
            return Vector3.Max(size * (longest > 500 ? 0.001f : longest > 20 ? 0.01f : 1), Vector3.one * 0.01f);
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
