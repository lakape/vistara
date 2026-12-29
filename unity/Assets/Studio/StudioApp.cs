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
using Vistara.Core.Sync;

namespace Vistara.Studio
{
    /// The Studio: holds the projects, and the other devices connect to it.
    public sealed class StudioApp : Workbench
    {
        Interface ui = null!;
        ProjectFolder? folder;
        StudioServer? server;
        PhotoScan? photos;

        public Rig Rig { get; private set; } = null!;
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
        protected override Room? RoomInView() => Rig.RoomInView(Project);
        protected override void Opened() => Rig.Frame(Project);
        protected override void LookAt(Vector3 place) => Rig.LookAt(place);
        protected override void Scaled(float by) => Rig.Scale(by);

        /// For tests: no port in the network and an own folder for the keys.
        public static bool IsPrivate { get; set; }
        static string Keys => System.IO.Path.Combine(Application.persistentDataPath, "identity");
        public static string Projects => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Vistara");

        void Awake()
        {
            Begin();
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

        void OnDestroy()
        {
            StopPhotos();
            Close();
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
            ui.Update();
        }

        void LateUpdate() => DrawSigns(Rig.Camera);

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
                if (bytes.Length < 12 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67) // glTF
                    throw new FormatException("Not a binary glTF.");
                var kept = await view.Keep(bytes, () => to.AddAsset(new MemoryStream(bytes), "glb"));
                if (into != server)
                    return false;
                if (!(kept is { } model) || !(model.Size.magnitude > 0 && model.Size.magnitude < 1e6f))
                    throw new FormatException("Nothing to see.");
                var size = Metres(model.Size);
                var spot = RoomInView() is { } room ? RoomMesh.FreeSpot(room, size) : Vector3.zero;
                var real = new Vec3(Math.Round(size.x, 4), Math.Round(size.y, 4), Math.Round(size.z, 4));
                var piece = new Furniture
                {
                    Id = Part.NewId(),
                    Name = System.IO.Path.GetFileNameWithoutExtension(file).Replace('_', ' ').Trim(),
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
