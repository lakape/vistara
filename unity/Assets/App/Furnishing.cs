using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.App
{
    /// How files become furniture and the look of walls. A copy on another device sends what it adds to the Studio by itself.
    public abstract partial class Workbench
    {
        /// What takes a while, as a key of the texts. Null if nothing does.
        public string? Busy { get; protected set; }
        /// From 0 to 1, or less than 0 if nobody knows.
        public float Progress { get; protected set; }

        /// A larger picture does not fit onto every graphics card.
        const long MostPicture = 64L << 20;

        /// More than this does not go to other devices.
        const long MostModel = 256L << 20;

        /// Puts the model of a file into the room in view, in its real size.
        public async Task<bool> Add(string file, string? name = null)
        {
            if (Busy != null || Shared == null)
                return false;
            var (into, to) = (Shared, Folder!);
            (Busy, Progress) = ("furniture.adding", -1);
            try
            {
                if (new FileInfo(file).Length > MostModel)
                    throw new FormatException("Too big.");
                var bytes = await Task.Run(() => File.ReadAllBytes(file));
                if (into != Shared)
                    return false;
                var (light, isLighter) = await ModelLightener.Run(bytes);
                if (into != Shared || !await Put(light, new Furniture { Name = name ?? NameOf(file) }, into, to))
                    return false;
                if (isLighter)
                    Say("furniture.lightened");
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                Say("furniture.add.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        CancellationTokenSource? loading;

        protected bool IsLoadingLink => loading != null;
        protected void StopLink() => loading?.Cancel();

        /// What a link of the user leads to. Null if there is nothing, and the user knows why.
        public async Task<WebLink.Found?> FromLink(Uri link)
        {
            if (Busy != null || Shared == null)
                return null;
            var into = Shared;
            (Busy, Progress) = ("shop.loading", -1);
            using var stop = loading = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                var found = await WebLink.Load(link, Path.Combine(Application.temporaryCachePath, "link"), p => Progress = p, stop.Token);
                if (into != Shared)
                    return null;
                if (found == null)
                    Say("shop.nothing");
                return found;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException || e is IOException || e is UnauthorizedAccessException || e is System.Net.WebException)
            {
                Say("shop.failed");
                return null;
            }
            finally
            {
                (Busy, loading) = (null, null);
            }
        }

        public static string NameOf(string file) => Path.GetFileNameWithoutExtension(file).Replace('_', ' ').Trim();

        /// Puts a stand-in for a piece into the room in view: what the photo shows of it, in the size that the shop gives.
        public async Task<bool> AddPhoto(string file, string name, Vec3 size)
        {
            if (Busy != null || Shared == null)
                return false;
            var (into, to) = (Shared, Folder!);
            (Busy, Progress) = ("photo_piece.adding", -1);
            try
            {
                var (glb, photo) = await CutOut(file, size, to);
                if (into != Shared || !await Put(glb, new Furniture { Name = name, Photo = photo, Size = size }, into, to))
                    return false;
                Busy = null;
                CutOutAdded(SelectedFurniture!);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                Say("photo_piece.failed");
                return false;
            }
            finally
            {
                Busy = null;
            }
        }

        /// A stand-in from a photo is in the room now.
        protected virtual void CutOutAdded(Furniture piece) { }

        static async Task<(byte[] Glb, string Photo)> CutOut(string file, Vec3 size, ProjectFolder to)
        {
            var bytes = ReadPicture(file);
            var picture = Read(bytes, true);
            var (width, height, pixels) = (picture.width, picture.height, picture.GetPixels32());
            Destroy(picture);
            return await Task.Run(() =>
            {
                var (rgb, cover) = (new byte[pixels.Length * 3], new byte[pixels.Length]);
                for (var i = 0; i < pixels.Length; i++)
                {
                    // Rows start at the bottom.
                    var place = (height - 1 - i / width) * width + i % width;
                    var p = OnWhite(pixels[i]);
                    (rgb[place * 3], rgb[place * 3 + 1], rgb[place * 3 + 2], cover[place]) = (p.r, p.g, p.b, pixels[i].a);
                }
                var piece = new PhotoPiece(width, height, rgb, cover);
                using var model = new MemoryStream();
                Glb.Write(model, piece.Mesh(size), piece.Png());
                return (model.ToArray(), to.AddAsset(new MemoryStream(bytes), TypeOf(bytes)));
            });
        }

        /// Null if another project is open by now.
        async Task<(string Asset, Vector3 Size)?> Keep(byte[] glb, SharedProject into, ProjectFolder to)
        {
            var kept = await view.Keep(glb, () => to.AddAsset(new MemoryStream(glb), "glb"));
            if (into != Shared)
                return null;
            if (!(kept is { } model) || !(model.Size.magnitude > 0 && model.Size.magnitude < 1e6f))
                throw new FormatException("There is nothing to see in this model.");
            return (model.Asset, Metres(model.Size));
        }

        static FormatException Gone => new FormatException("Another project is open now.");

        /// For a piece that somebody else puts into the room.
        public async Task<(string Asset, Vec3 Size)> KeepModel(byte[] glb)
        {
            var (into, to) = (Shared ?? throw Gone, Folder!);
            var (light, _) = await ModelLightener.Run(glb);
            var (asset, size) = into == Shared ? await Keep(light, into, to) ?? throw Gone : throw Gone;
            return (asset, new Vec3(Math.Round(size.x, 4), Math.Round(size.y, 4), Math.Round(size.z, 4)));
        }

        public async Task<(string Asset, string Photo)> KeepPhoto(string file, Vec3 size)
        {
            var (into, to) = (Shared ?? throw Gone, Folder!);
            var (glb, photo) = await CutOut(file, size, to);
            var (asset, _) = into == Shared ? await Keep(glb, into, to) ?? throw Gone : throw Gone;
            return (asset, photo);
        }

        /// Keeps the model and has the piece stand at a free place. Without a size it gets that of the model.
        async Task<bool> Put(byte[] glb, Furniture like, SharedProject into, ProjectFolder to)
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

        /// Covers the selected surface with a picture, for example of a wallpaper.
        public bool CoverWith(string file)
        {
            if (!(SelectedRoom is { } room) || Folder == null)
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
                var asset = Folder.AddAsset(new MemoryStream(small.EncodeToJPG(90)), "jpg");
                Destroy(picture);
                Destroy(small);
                Do(Cover(Selected!.Area, _ => new Core.Material { Texture = asset, TextureSize = new Vec2(1, (double)height / width) }));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
            {
                Say("photo_piece.failed");
                return false;
            }
        }

        /// Makes a PNG of a WebP, which Unity cannot read. Null if it does not work. Every app has another way to do it.
        public static Func<byte[], byte[]?> FromWebP { get; protected set; } = _ => null;

        /// A PNG or JPEG.
        protected static byte[] ReadPicture(string file)
        {
            if (new FileInfo(file).Length > MostPicture)
                throw new FormatException("Too big.");
            var bytes = File.ReadAllBytes(file);
            return !ModelFile.IsWebP(bytes) ? bytes : FromWebP(bytes) ?? throw new FormatException("Not a picture.");
        }

        protected static string TypeOf(byte[] picture) => picture[0] == 0x89 ? "png" : "jpg";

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

        static Color32 OnWhite(Color32 p) => Color32.Lerp(new Color32(255, 255, 255, 255), new Color32(p.r, p.g, p.b, 255), p.a / 255f);

        protected static Texture2D Read(byte[] bytes, bool keepsClear = false)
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
            if (!keepsClear && pixels.Any(p => p.a < 255))
            {
                for (var i = 0; i < pixels.Length; i++)
                    pixels[i] = OnWhite(pixels[i]);
                picture.SetPixels32(pixels);
                picture.Apply();
            }
            return picture;
        }
    }
}
