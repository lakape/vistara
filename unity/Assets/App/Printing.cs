using System;
using System.IO;
using System.Linq;
using UnityEngine.UIElements;
using Vistara.Core;

namespace Vistara.App
{
    public abstract partial class Workbench
    {
        /// The assets folder of the open project, or null if none is open.
        public string? AssetsPath => Folder == null ? null : Path.Combine(Folder.Path, "assets");
    }

    /// 3D print export options and preview shared between the Studio and the Android app.
    public sealed class PrintCard
    {
        static readonly double[] RoomScales = { 0, 50, 100, 200 };
        static readonly string[] RoomScaleKeys = { "print.scale.fit", "print.scale.50", "print.scale.100", "print.scale.200" };
        static readonly double[] PieceScales = { 0, 1, 10, 20 };
        static readonly string[] PieceScaleKeys = { "print.scale.fit", "print.scale.1", "print.scale.10", "print.scale.20" };

        PrintFormat format = PrintFormat.ThreeMf;
        int scaleIndex;
        bool singlePiece;
        bool allStoreys;
        bool includeFurniture = true;
        bool includeCeiling;
        (Project? Project, PrintOptions? Options, PrintBuild? Build) cached;

        /// Bumped on every toggle so the host UI redraws.
        public int Revision { get; private set; }

        public void Open(Workbench work)
        {
            singlePiece = work.SelectedFurniture != null;
            allStoreys = work.Levels.Count <= 1;
            scaleIndex = 0;
            cached = default;
            Revision++;
        }

        public PrintOptions Options(Workbench work)
        {
            var piece = singlePiece ? work.SelectedFurniture : null;
            var scales = piece != null ? PieceScales : RoomScales;
            var scale = scales[Math.Clamp(scaleIndex, 0, scales.Length - 1)];
            return new PrintOptions
            {
                Format = format,
                Scale = scale,
                IncludeFurniture = includeFurniture,
                IncludeCeiling = includeCeiling,
                Storey = piece == null && !allStoreys && work.Levels.Count > 1 ? work.Storey : (int?)null,
                FurnitureId = piece?.Id,
            };
        }

        public void Draw(VisualElement card, Workbench work, string actionKey, Action<PrintBuild, PrintOptions, string> onExport, Action onClose)
        {
            var selectedPiece = work.SelectedFurniture;
            var hasRooms = work.Project.Rooms.Count > 0;
            if (selectedPiece == null)
                singlePiece = false;
            else if (!hasRooms)
                singlePiece = true;

            if (selectedPiece != null && hasRooms)
            {
                Label(card, "print.scope");
                Choice(card, new[] { "print.scope.piece", "print.scope.home" }, singlePiece ? 0 : 1, i =>
                {
                    singlePiece = i == 0;
                    scaleIndex = 0;
                });
            }
            if (!singlePiece && work.Levels.Count > 1)
            {
                Label(card, "storey.title");
                Choice(card, new[] { "print.scope.storey", "print.scope.all" }, allStoreys ? 1 : 0, i => allStoreys = i == 1);
            }

            Label(card, "print.scale");
            var keys = singlePiece ? PieceScaleKeys : RoomScaleKeys;
            Choice(card, keys, Math.Clamp(scaleIndex, 0, keys.Length - 1), i => scaleIndex = i);

            Label(card, "print.format");
            Choice(card, new[] { "print.format.3mf", "print.format.stl" }, format == PrintFormat.ThreeMf ? 0 : 1, i => format = i == 0 ? PrintFormat.ThreeMf : PrintFormat.Stl);

            if (!singlePiece)
            {
                if (work.Project.Furniture.Any(f => f.Source != FurnitureSource.Outside))
                {
                    var furniture = new Toggle(Texts.Get("print.furniture")) { name = "print.furniture", value = includeFurniture };
                    furniture.RegisterValueChangedCallback(e =>
                    {
                        includeFurniture = e.newValue;
                        Revision++;
                    });
                    card.Add(furniture);
                }
                var ceiling = new Toggle(Texts.Get("print.ceiling")) { name = "print.ceiling", value = includeCeiling };
                ceiling.RegisterValueChangedCallback(e =>
                {
                    includeCeiling = e.newValue;
                    Revision++;
                });
                card.Add(ceiling);
            }

            var options = Options(work);
            var build = Build(work, options);
            var info = new Label(build.IsEmpty
                ? Texts.Get("print.empty")
                : Texts.Get("print.size",
                    ("scale", $"1:{Math.Round(build.Scale)}"),
                    ("width", Math.Round(build.WidthMm).ToString(Texts.Culture)),
                    ("depth", Math.Round(build.DepthMm).ToString(Texts.Culture)),
                    ("height", Math.Round(build.HeightMm).ToString(Texts.Culture))))
            { name = "print.size" };
            card.Add(info);

            var hint = new Label(Texts.Get("print.hint"));
            hint.AddToClassList("help");
            card.Add(hint);

            var row = new VisualElement { name = "row" };
            row.AddToClassList("row");
            card.Add(row);
            row.Add(new Button(onClose) { name = "scan.close", text = Texts.Get("scan.close") });
            var export = new Button(() =>
            {
                var baseName = singlePiece && selectedPiece != null
                    ? (!string.IsNullOrWhiteSpace(selectedPiece.Name) ? selectedPiece.Name : selectedPiece.Category)
                    : work.Project.Name;
                var fileName = PrintModel.SafeFileName(baseName, options.Format);
                onExport(build, options, fileName);
            }) { name = actionKey, text = Texts.Get(actionKey) };
            export.AddToClassList("main");
            export.SetEnabled(!build.IsEmpty);
            row.Add(export);
        }

        PrintBuild Build(Workbench work, PrintOptions options)
        {
            if (ReferenceEquals(cached.Project, work.Project) && options.Equals(cached.Options) && cached.Build != null)
                return cached.Build;
            var build = PrintModel.Build(work.Project, work.AssetsPath, options);
            cached = (work.Project, options, build);
            return build;
        }

        static void Label(VisualElement parent, string key) => parent.Add(new Label(Texts.Get(key)));

        void Choice(VisualElement parent, string[] keys, int chosen, Action<int> choose)
        {
            var row = new VisualElement { name = "choice" };
            row.AddToClassList("choice");
            parent.Add(row);
            for (var i = 0; i < keys.Length; i++)
            {
                var index = i;
                var button = new Button(() =>
                {
                    choose(index);
                    Revision++;
                }) { name = keys[i], text = Texts.Get(keys[i]) };
                button.EnableInClassList("chosen", i == chosen);
                row.Add(button);
            }
        }
    }
}
