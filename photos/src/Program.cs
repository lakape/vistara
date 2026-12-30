using System.Globalization;
using Vistara.Core;
using Vistara.Photos;

const string Usage = """
    vistara-photos <folder with photos> <scan folder> [--distance <file.json>] [--colmap <path>] [--depth-model <file.onnx>] [--places <scan folder>]

      --distance     one measured distance: { "metres": 2.5, "points": [[{ "photo": "a.jpg", "x": 1, "y": 2 }, ...], [...]] }
                     Each of the 2 points is marked in at least 2 photos, in pixels from the upper left corner of the upright photo.
      --colmap       otherwise VISTARA_COLMAP, then PATH
      --depth-model  Depth Anything 3 Metric as ONNX, otherwise VISTARA_DEPTH_MODEL
      --places       the scan of a phone that noted where it took these photos

    vistara-photos --surface <scan folder> <mesh.ply>

      Builds the surface of a phone scan again from its depth pictures, finer than the phone could. The scan stays as it is.

    vistara-photos --plan <file.pdf|file.dxf> <picture.png> [--page <number>]

      Draws a floor plan. The line at the end has the number of pages and the real width in metres, if the file says it.

    vistara-photos --picture <file.webp> <picture.png>

      Makes a PNG of it, without what the file says about the place and the camera.

    vistara-photos --piece <photo.png|photo.jpg> <model.glb> --size <width,height,depth> --shape-model <folder>

      Guesses the whole shape of a piece of furniture. The size is in metres, and the folder has BiRefNet and the two parts of TripoSR as ONNX.

    Prints one JSON object per line. The line "cancel" on the input or Ctrl+C stops it, and the next start goes on from there.
    """;

var report = new Report(Console.Out);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
try
{
    var (folders, options) = (new List<string>(), new Dictionary<string, string>());
    var isPlan = args.FirstOrDefault() == "--plan";
    var isPicture = args.FirstOrDefault() == "--picture";
    var isPiece = args.FirstOrDefault() == "--piece";
    var isSurface = args.FirstOrDefault() == "--surface";
    for (var i = isPlan || isPicture || isPiece || isSurface ? 1 : 0; i < args.Length; i++)
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
            folders.Add(args[i]);
        else if ((isPlan ? args[i] is "--page" : isPiece ? args[i] is "--size" or "--shape-model" : !isPicture && !isSurface && args[i] is "--distance" or "--colmap" or "--depth-model" or "--places") && i + 1 < args.Length)
            options[args[i]] = args[++i];
        else
            folders.Clear();
    double[] size = [.. options.GetValueOrDefault("--size", "").Split(',').Select(n => double.TryParse(n, CultureInfo.InvariantCulture, out var metres) ? metres : 0)];
    if (folders.Count != 2 || isPiece && (size.Length != 3 || size.Any(n => !(n > 0)) || !options.ContainsKey("--shape-model")))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
    if (isPicture)
    {
        WebPicture.Convert(folders[0], folders[1]);
        report.Line(new { result = "done" });
        return 0;
    }
    if (isPlan)
    {
        var page = PlanPage.Read(folders[0], int.TryParse(options.GetValueOrDefault("--page", "1"), out var number) ? number : 1);
        page.Picture.SavePng(folders[1]);
        report.Line(new { result = "done", pages = page.Pages, metres = page.Metres, exact = page.Exact });
        return 0;
    }
    new Thread(() =>
    {
        while (Console.In.ReadLine() is { } line)
            if (line.Trim() == "cancel")
                stop.Cancel();
    })
    { IsBackground = true }.Start();

    if (isPiece)
    {
        File.WriteAllBytes(folders[1], PieceShape.Make(Image.OnWhite(File.ReadAllBytes(folders[0])), new Vec3(size[0], size[1], size[2]), options["--shape-model"], stop.Token));
        report.Line(new { result = "done" });
        return 0;
    }
    if (isSurface)
    {
        var mesh = SensorSurface.Make(folders[0], d => report.Step("surface", d), stop.Token);
        using (var made = new BufferedStream(File.Create(folders[1]), 1 << 20))
            Ply.Write(made, mesh);
        report.Line(new { result = "done" });
        return 0;
    }
    var folder = Path.GetFullPath(folders[1]);
    var order = new Order(Path.GetFullPath(folders[0]), folder)
    {
        Distance = options.TryGetValue("--distance", out var file) ? Measured.Read(file) : null,
        Colmap = options.GetValueOrDefault("--colmap"),
        DepthModel = options.GetValueOrDefault("--depth-model"),
        Places = options.GetValueOrDefault("--places"),
    };
    var result = new Reconstruction(order, report, stop.Token).Run();
    Directory.Delete(Path.Combine(folder, "work"), true);
    report.Line(result);
    return 0;
}
catch (Exception e)
{
    if (stop.IsCancellationRequested)
    {
        report.Line(new { result = "cancelled" });
        return 3;
    }
    // The message of any other error may name a path.
    var problem = e as Problem ?? e.GetBaseException() as Problem;
    report.Failed(problem?.Reason ?? "internal", problem != null ? problem.Detail : e.GetBaseException().GetType().Name);
    return 1;
}
