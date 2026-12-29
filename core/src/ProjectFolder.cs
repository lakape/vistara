using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Vistara.Core
{
    /// project.json, assets/<hash>.<type> and scans/<id>/. Rebuildable files go to cache/.
    public sealed class ProjectFolder
    {
        readonly string file;

        public ProjectFolder(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            file = System.IO.Path.Combine(Path, "project.json");
        }

        public string Path { get; }
        public string Cache => Folder("cache");

        /// Creates the folder. Refuses one that already holds a project.
        public static ProjectFolder Create(string path, Project project)
        {
            var folder = new ProjectFolder(path);
            if (File.Exists(folder.file))
                throw new IOException("There is a project already.");
            folder.Save(project);
            return folder;
        }

        public Project Load()
        {
            var json = File.ReadAllText(file);
            CheckNotNewer(json, Project.CurrentFormat);
            var project = Json.Read<Project>(json);
            Rules.Check(project);
            return project;
        }

        /// A crash or a full disk leaves the old file. The version before stays as project.json.bak.
        public void Save(Project project)
        {
            Rules.Check(project);
            Replace(file, Json.Write(project), file + ".bak");
        }

        /// Stores the content once, however often it is added, and returns its name.
        public string AddAsset(Stream content, string type)
        {
            var folder = Folder("assets");
            var temporary = System.IO.Path.Combine(folder, Part.NewId() + ".tmp");
            try
            {
                string name;
                using (var hash = SHA256.Create())
                using (var target = new FileStream(temporary, FileMode.CreateNew))
                {
                    using (var both = new CryptoStream(target, hash, CryptoStreamMode.Write, true))
                        content.CopyTo(both);
                    target.Flush(true);
                    name = BitConverter.ToString(hash.Hash!).Replace("-", "").ToLowerInvariant() + "." + type;
                }
                var path = Asset(name);
                if (!File.Exists(path))
                    File.Move(temporary, path);
                return name;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        public string Asset(string name) =>
            Rules.IsAsset(name) ? System.IO.Path.Combine(Path, "assets", name) : throw new FormatException("Not an asset.");

        public string ScanFolder(string id) =>
            Rules.IsId(id) ? System.IO.Path.Combine(Path, "scans", id) : throw new FormatException("Not a scan.");

        public Scan LoadScan(string id) => ReadScan(ScanFolder(id));

        /// Also reads a scan outside a project, for example one that has just arrived.
        public static Scan ReadScan(string folder)
        {
            var json = File.ReadAllText(System.IO.Path.Combine(folder, "scan.json"));
            CheckNotNewer(json, Scan.CurrentFormat);
            var scan = Json.Read<Scan>(json);
            Rules.Check(scan);
            return scan;
        }

        /// Write mesh, photos and depth first: scan.json says that the scan is complete.
        public static void WriteScan(string folder, Scan scan)
        {
            Rules.Check(scan);
            Directory.CreateDirectory(folder);
            Replace(System.IO.Path.Combine(folder, "scan.json"), Json.Write(scan), null);
        }

        /// Makes a scan of a folder with nothing but photos/<name>.jpg in it.
        public static void WritePhotos(string folder, string id) => WriteScan(folder, new Scan
        {
            Id = id,
            Loose = Directory.GetFiles(System.IO.Path.Combine(folder, "photos")).Select(f => "photos/" + System.IO.Path.GetFileName(f)).OrderBy(f => f, StringComparer.Ordinal).ToArray(),
        });

        // A newer file has fields this version does not know. Say "newer", not "malformed".
        static void CheckNotNewer(string json, int current)
        {
            try
            {
                if ((int?)Newtonsoft.Json.Linq.JObject.Parse(json)["format"] > current)
                    throw new NewerFormatException();
            }
            catch (Exception e) when (e is Newtonsoft.Json.JsonException || e is ArgumentException || e is OverflowException)
            {
                throw new FormatException("Not a valid file.", e);
            }
        }

        internal static void Replace(string file, string text, string? backup)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create))
            {
                var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(file))
                File.Replace(temporary, file, backup);
            else
                File.Move(temporary, file);
        }

        string Folder(string name) => Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;
    }
}
