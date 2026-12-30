using System.Globalization;
using System.Numerics;

namespace Vistara.Photos;

sealed record Order(string Photos, string Scan)
{
    public Measured? Distance { get; init; }
    public string? Colmap { get; init; }
    public string? DepthModel { get; init; }
    /// The folder of a scan that says where the photos were taken.
    public string? Places { get; init; }
}

sealed record Left(string Photo, string Reason, string? Near);

/// Everything is a code. The texts are in texts/, under photos.*.
sealed record Result(string Scale, int Photos, int Placed, IReadOnlyList<Left> Left, IReadOnlyList<string> Advice)
{
    [System.Text.Json.Serialization.JsonPropertyName("result")]
    public string Kind => "done";
}

/// From a folder with photos to a scan. Everything on the way lies in work/ inside the scan folder. It is kept when the user cancels,
/// so that the next start goes on from there, and deleted at the end.
sealed class Reconstruction(Order order, Report report, CancellationToken cancel)
{
    /// Longer side of the photos in which COLMAP compares surfaces. Twice as much takes 4 times as long and finds less on weak textures.
    const int Dense = 800;

    readonly string work = Path.Combine(order.Scan, "work");
    readonly Places? noted = Places.Read(order.Places);

    public Result Run()
    {
        var program = Colmap.Find(order.Colmap) ?? throw new Problem("no_colmap");
        var model = Network.Find(order.DepthModel);
        if (model != null && !File.Exists(model))
            throw new Problem("no_depth_model");
        if (!Directory.Exists(order.Photos))
            throw new Problem("no_photos");
        var files = Album.Files(order.Photos);
        ScanFolder.Prepare(order.Scan, work, Album.Key(files));
        try
        {
            return Run(files, program, model);
        }
        catch
        {
            ScanFolder.Clean(order.Scan);
            throw;
        }
    }

    Result Run(string[] files, string program, string? model)
    {
        var colmap = new Colmap(program, work, cancel);
        var cuda = (colmap.Try(null, 1, "help") ?? throw new Problem("no_colmap")).Contains("with CUDA");
        if (!cuda && model == null)
            throw new Problem("no_dense");

        var photos = Album.Open(files, work, d => report.Step("photos", d), cancel);
        var used = photos.Where(p => p.Reason == null).ToArray();
        if (used.Length < 3)
            throw new Problem("few_photos");
        // Only here, and only in memory.
        var exif = used.ToDictionary(p => p.Number, p => Exif.Read(File.ReadAllBytes(Path.Combine(order.Photos, p.File))));

        var sparse = Cameras(colmap, used, exif);
        var taken = Model.Read(Path.Combine(work, sparse));
        var placed = taken.Views.Select(v => v.Name[..4]).ToHashSet();
        float? measured = order.Distance == null ? null : Scale.FromDistance(order.Distance, name =>
            used.FirstOrDefault(p => p.File == name) is { } p && taken.Views.FirstOrDefault(v => v.Name[..4] == p.Number) is { } view ? (view, p.Shrink) : null);

        Straight(colmap, sparse, "flat", Album.Size);
        var flat = Model.Read(Path.Combine(work, "flat", "sparse"));
        // Where the phone has said where the photos were taken, the depth maps already agree to about 5 cm. Comparing the photos pixel by pixel as well
        // is no better and takes 4 times as long.
        var exact = cuda && !(model != null && Done("phone"));
        // What is missing is not waited for.
        (stereoDone, guessDone, toMeasure) = (exact ? 0 : 1, model == null ? 1 : 0, flat.Views.Count);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var stereo = Task.Run(() => exact && Stereo(new Colmap(program, work, both.Token), sparse, flat.Views.Count));
        IReadOnlyList<float[]>? guesses = null;
        try
        {
            if (model != null)
                guesses = Guess(model, flat.Views);
        }
        catch
        {
            // No program is left behind.
            both.Cancel();
            ((IAsyncResult)stereo).AsyncWaitHandle.WaitOne();
            throw;
        }
        var compared = stereo.GetAwaiter().GetResult();
        if (!compared && model == null)
            throw new Problem("no_dense");
        cancel.ThrowIfCancellationRequested();

        var places = Scale.FromPlaces([.. taken.Views.Where(v => exif[v.Name[..4]].Place != null).Select(v => (v.Position, exif[v.Name[..4]].Place!.Value))]);
        var phone = noted?.Fit([.. taken.Views.Select(v => (v, used.First(p => p.Number == v.Name[..4])))]);
        var kind = measured != null ? "distance" : phone != null ? "phone" : places != null ? "gps" : "guess";
        var (views, vertices, triangles, classes) = Surface(flat, guesses, measured ?? phone?.Scale ?? places?.Fit.Scale, phone ?? (places is { Wide: true } p ? p.Fit : null));
        if (triangles.Length < 300)
            throw new Problem("no_surface");

        ScanFolder.Write(order.Scan, Path.Combine(work, "flat", "images"), views, vertices, triangles, classes, d => report.Step("write", d), cancel);

        var left = photos.Where(p => !placed.Contains(p.Number)).Select(p => new Left(p.File, p.Reason ?? "overlap", p.Reason != null ? null : Near(p, photos, placed))).ToArray();
        var advice = new List<string>();
        if (left.Count(l => l.Reason == "overlap") * 10 > photos.Count)
            advice.Add("overlap");
        if (used.Length < 20)
            advice.Add("more_photos");
        // In a home the camera is never far from what it sees.
        if (Linear.Median(views.SelectMany(v => v.Depth.Where((d, i) => d > 0 && i % 97 == 0))) < 6 && !classes.Contains(Axes.Ceiling))
            advice.Add("ceiling");
        if (!compared && (exact || !Done("phone")))
            advice.Add("no_cuda");
        if (model == null)
            advice.Add("no_depth_model");
        return new Result(kind, photos.Count, views.Count, left, advice);
    }

    static string? Near(Photo photo, IReadOnlyList<Photo> photos, HashSet<string> placed)
    {
        var at = photos.ToList().IndexOf(photo);
        return photos.Select((p, i) => (p, off: Math.Abs(i - at))).Where(x => placed.Contains(x.p.Number)).OrderBy(x => x.off).Select(x => x.p.File).FirstOrDefault();
    }

    /// Returns the folder of the largest model.
    string Cameras(Colmap colmap, Photo[] used, IReadOnlyDictionary<string, Exif> exif)
    {
        if (!Done("cameras"))
        {
            foreach (var file in Directory.GetFiles(work, "matches.db*"))
                File.Delete(file);
            Fresh("sparse");
            File.Delete(Path.Combine(work, "phone.done"));
            try
            {
                void Step(double from, double to, double done) => report.Step("cameras", from + (to - from) * done);
                // Now and then COLMAP crashes on a set of matches, each time again. Finding the matches anew gives another set.
                bool? worked = null;
                for (var tries = 0; tries < 3 && worked == null && noted != null && noted.Know(used); tries++)
                {
                    worked = WithPlaces(colmap, used, noted, Step);
                    if (worked == true)
                    {
                        Finish("phone");
                        Finish("cameras");
                        return "sparse/0";
                    }
                    foreach (var file in Directory.GetFiles(work, "matches.db*"))
                        File.Delete(file);
                    Fresh("sparse");
                }
                var seen = 0;
                foreach (var group in used.GroupBy(p => (p.Width, p.Height, exif[p.Number].Camera)))
                {
                    var (width, height) = (Math.Round(group.Key.Width / group.First().Shrink), Math.Round(group.Key.Height / group.First().Shrink));
                    var list = Path.Combine(work, "group.txt");
                    File.WriteAllLines(list, group.Select(p => p.Number + ".jpg"));
                    var before = seen;
                    seen += group.Count();
                    // Few photos cannot tell more about a lens.
                    var simple = group.Count() < 5;
                    var arguments = new List<string>
                    {
                        "feature_extractor", "--database_path", "matches.db", "--image_path", "images", "--image_list_path", "group.txt",
                        "--ImageReader.single_camera", "1", "--ImageReader.camera_model", simple ? "SIMPLE_RADIAL" : "OPENCV",
                    };
                    // Where a photo does not say, the main camera of a phone is likely, about 26 mm on a full frame. COLMAP would assume a much narrower view.
                    var pixels = (exif[group.First().Number].Focal ?? 0.6) * Math.Sqrt(width * width + height * height);
                    double[] values = simple ? [pixels, width / 2, height / 2, 0] : [pixels, pixels, width / 2, height / 2, 0, 0, 0, 0];
                    arguments.AddRange(["--ImageReader.camera_params", string.Join(',', values.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture)))]);
                    OnGpuOrNot(colmap, "FeatureExtraction", d => Step(0, 0.2, (before + (seen - before) * d) / used.Length), group.Count(), arguments);
                }
                OnGpuOrNot(colmap, "FeatureMatching", d => Step(0.2, 0.5, d), 1, ["exhaustive_matcher", "--database_path", "matches.db", "--ExhaustiveMatching.block_size", "20"]);
                Directory.CreateDirectory(Path.Combine(work, "sparse"));
                if (colmap.Try(d => Step(0.5, 1, d), used.Length, "mapper", "--database_path", "matches.db", "--image_path", "images", "--output_path", "sparse") == null)
                    throw new Problem("no_overlap");
            }
            finally
            {
                // It holds the focal lengths the photos named.
                foreach (var file in Directory.GetFiles(work, "matches.db*").Append(Path.Combine(work, "group.txt")))
                    File.Delete(file);
            }
            Finish("cameras");
        }
        report.Step("cameras", 1);
        var best = Directory.GetDirectories(Path.Combine(work, "sparse")).Where(d => File.Exists(Path.Combine(d, "images.bin"))).MaxBy(Model.Count);
        return best != null && Model.Count(best) >= 3 ? "sparse/" + Path.GetFileName(best) : throw new Problem("no_overlap");
    }

    /// The phone has noted where the photos were taken, and the photos themselves make that exact. False if they do not fit to it, null if COLMAP crashed.
    bool? WithPlaces(Colmap colmap, Photo[] used, Places noted, Action<double, double, double> step)
    {
        var list = Path.Combine(work, "group.txt");
        File.WriteAllLines(list, used.Select(p => p.Number + ".jpg"));
        OnGpuOrNot(colmap, "FeatureExtraction", d => step(0, 0.4, d), used.Length, ["feature_extractor", "--database_path", "matches.db", "--image_path", "images", "--image_list_path", "group.txt",
            "--ImageReader.single_camera_per_image", "1", "--ImageReader.camera_model", "PINHOLE", "--ImageReader.camera_params", string.Join(",", noted.Lens(used[0]).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)))]);
        File.WriteAllLines(list, noted.Pairs(used));
        OnGpuOrNot(colmap, "FeatureMatching", d => step(0.4, 0.7, d), 1, ["matches_importer", "--database_path", "matches.db", "--match_list_path", "group.txt", "--match_type", "pairs"]);

        Fresh("noted");
        noted.Write(Path.Combine(work, "noted"), used);
        // A phone is a few pixels off, so the first round accepts more than the last. That one only finds the points again.
        double[] most = [16, 8, 4, 4];
        for (var round = 0; round < most.Length; round++)
        {
            var (isLast, limit) = (round == most.Length - 1, most[round].ToString(CultureInfo.InvariantCulture));
            var to = isLast ? "sparse/0" : "near";
            Directory.CreateDirectory(Path.Combine(work, to));
            if (colmap.Try(null, 1, "point_triangulator", "--database_path", "matches.db", "--image_path", "images", "--input_path", round == 0 ? "noted" : "fitted", "--output_path", to,
                    "--Mapper.filter_max_reproj_error", limit, "--Mapper.tri_merge_max_reproj_error", limit, "--Mapper.tri_complete_max_reproj_error", limit) == null)
                return null;
            step(0.7, 1, (round + 1.0) / most.Length);
            if (isLast)
                break;
            PoseFit.Run(Path.Combine(work, "near"), Path.Combine(work, "noted"), Path.Combine(work, "fitted"));
            Fresh("near");
        }
        Fresh("noted");
        Fresh("fitted");
        var model = Model.Read(Path.Combine(work, "sparse/0"));
        // Without anything in common the photos are of something else than the places.
        return model.Views.Count >= 3 && model.Points.Count >= used.Length * 5;
    }

    /// On the processor each thread needs about a gigabyte for a photo, so there it gets smaller photos and few threads.
    static void OnGpuOrNot(Colmap colmap, string group, Action<double> progress, int total, List<string> arguments)
    {
        if (colmap.Try(progress, total, [.. arguments]) == null)
            colmap.Run(progress, total, [.. arguments, $"--{group}.use_gpu", "0", $"--{group}.num_threads", "4", .. group == "FeatureExtraction" ? new[] { "--FeatureExtraction.max_image_size", "2000" } : []]);
    }

    /// Photos without the bend of the lens.
    void Straight(Colmap colmap, string sparse, string folder, int size)
    {
        if (Done(folder))
            return;
        Fresh(folder);
        colmap.Run(null, 1, "image_undistorter", "--image_path", "images", "--input_path", sparse, "--output_path", folder, "--output_type", "COLMAP",
            "--max_image_size", size.ToString(CultureInfo.InvariantCulture), "--jpeg_quality", "92", "--num_patch_match_src_images", "10");
        Finish(folder);
    }

    /// Compares each photo with its neighbours, pixel by pixel. Exact where there is texture, empty where there is none.
    bool Stereo(Colmap colmap, string sparse, int count)
    {
        Straight(colmap, sparse, "dense", Dense);
        if (Done("stereo"))
            return true;
        // It goes through all views twice and names each one, but not in their order.
        var named = 0;
        void Progress(double _) => Depths(stereo: Math.Min(1, Interlocked.Increment(ref named) / (count * 2.0)));
        var worked = colmap.Try(Progress, count, "patch_match_stereo", "--workspace_path", "dense", "--PatchMatchStereo.window_step", "2",
            "--PatchMatchStereo.num_iterations", "4", "--PatchMatchStereo.cache_size", "4") != null;
        if (worked)
            Finish("stereo");
        Depths(stereo: 1);
        return worked;
    }

    IReadOnlyList<float[]> Guess(string file, IReadOnlyList<View> views)
    {
        var folder = Directory.CreateDirectory(Path.Combine(work, "guess")).FullName;
        Network? network = null;
        try
        {
            return [.. views.Select((view, i) =>
            {
                cancel.ThrowIfCancellationRequested();
                Depths(guess: (double)i / views.Count);
                var kept = Path.Combine(folder, view.Name[..4]);
                var depth = new float[Network.Size * Network.Size];
                if (File.Exists(kept))
                    Buffer.BlockCopy(File.ReadAllBytes(kept), 0, depth, 0, depth.Length * 4);
                else
                {
                    network ??= new Network(file);
                    depth = network.Estimate(Image.Decode(File.ReadAllBytes(Path.Combine(work, "flat", "images", view.Name))), view.Camera);
                    var bytes = new byte[depth.Length * 4];
                    Buffer.BlockCopy(depth, 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(kept + ".tmp", bytes);
                    File.Move(kept + ".tmp", kept);
                }
                return depth;
            })];
        }
        finally
        {
            network?.Dispose();
            Depths(guess: 1);
        }
    }

    double stereoDone, guessDone;
    int toMeasure;

    /// Both run at the same time. The slower one counts.
    void Depths(double? stereo = null, double? guess = null)
    {
        (stereoDone, guessDone) = (stereo ?? stereoDone, guess ?? guessDone);
        report.Step("depth", Math.Min(stereoDone, guessDone), toMeasure);
    }

    (IReadOnlyList<DepthMap> Views, Vector3[] Vertices, int[] Triangles, byte[] Classes) Surface(Model flat, IReadOnlyList<float[]>? guesses, float? scale, Similarity? upright)
    {
        report.Step("surface", 0);
        const int Size = Network.Size;
        float[]? Factors() => guesses == null ? null : [.. flat.Views.Select((v, i) => DepthMap.From(v, Size, Size, guesses[i], true).Factor(flat.Points) ?? float.NaN)];
        var factors = Factors();
        var usual = factors == null ? float.NaN : Linear.Median(factors.Where(float.IsFinite));
        if (!float.IsFinite(usual))
            usual = 1;

        // Upright, in metres, around the middle of the cameras.
        var up = upright is { } u ? Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(u.Turn)) : Axes.Up(flat.Views);
        // Without the network all there is to go by is that most things in a home are about 2.5 m from the camera.
        var metres = scale ?? (guesses != null ? 1 / usual : 2.5f / Linear.Median(flat.Views.SelectMany(v => v.Points.Select(i => v.ToCamera(flat.Points[i]).Z))));
        if (!float.IsFinite(metres))
            metres = 1;
        var turn = Linear.Between(up, Vector3.UnitY);
        var middle = Vector3.Transform(flat.Views.Aggregate(Vector3.Zero, (s, v) => s + v.Position) / flat.Views.Count, turn) * metres;
        var model = flat.Moved(new Similarity(metres, turn, -middle));

        var maps = new DepthMap[model.Views.Count];
        Parallel.For(0, maps.Length, i =>
        {
            var view = model.Views[i];
            var stereo = DepthMap.FromColmap(flat.Views[i], Path.Combine(work, "dense", "stereo", "depth_maps", view.Name + ".geometric.bin"));
            stereo?.Scale(metres);
            if (guesses == null)
            {
                maps[i] = new DepthMap(view, Size, stereo?.Height ?? Size, stereo?.Depth ?? new float[Size * Size]);
                return;
            }
            maps[i] = DepthMap.From(view, Size, Size, guesses[i], true);
            maps[i].Scale((float.IsFinite(factors![i]) ? factors[i] : usual) * metres);
            maps[i].Fit(model.Points);
            if (stereo != null)
                maps[i].Fit(stereo.Depth);
        });

        if (guesses != null)
            Agreement.Reach(maps, model.Points, cancel);

        var usualDepth = Linear.Median(maps.SelectMany(m => m.Depth.Where((d, i) => d > 0 && i % 97 == 0)));
        if (!float.IsFinite(usualDepth))
            throw new Problem("no_surface");
        // About 2 pixels of a depth map, and no finer than what a phone with a depth sensor brings.
        var cell = MathF.Max(0.025f, usualDepth * 0.006f);
        var least = 1 / MathF.Pow(usualDepth * 2.5f, 2);
        (Vector3[] Vertices, int[] Triangles) Merge(float size) =>
            Volume.Merge([.. maps.AsParallel().AsOrdered().Select(m => (m, m.Clean(usualDepth * 4)))], size, least, cancel);

        report.Step("surface", 0.1);
        for (var round = 0; ; round++)
        {
            var (vertices, triangles) = Merge(round == 0 ? cell * 2 : cell);
            if (triangles.Length == 0)
                throw new Problem("no_surface");
            var straight = Axes.Straighten(vertices, triangles, upright != null);
            for (var i = 0; i < maps.Length; i++)
                maps[i] = maps[i].Moved(straight);
            report.Step("surface", 0.4 + round * 0.6);
            if (round == 0)
            {
                // Half the size makes 4 times as many triangles. A million is what the import still handles quickly.
                cell *= MathF.Max(1, MathF.Sqrt(triangles.Length / 3 * 4 / 1e6f));
                continue;
            }
            for (var i = 0; i < vertices.Length; i++)
                vertices[i] = straight.Apply(vertices[i]);
            return (maps, vertices, triangles, Axes.Classes(vertices, triangles));
        }
    }

    bool Done(string step) => File.Exists(Path.Combine(work, step + ".done"));

    void Finish(string step) => File.WriteAllText(Path.Combine(work, step + ".done"), "");

    void Fresh(string folder)
    {
        if (Directory.Exists(Path.Combine(work, folder)))
            Directory.Delete(Path.Combine(work, folder), true);
    }
}
