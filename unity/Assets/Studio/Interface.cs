using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.Studio
{
    /// The bar, the panel on the right and what lies in front of them. It is built again when something has changed.
    public sealed partial class Interface : Forms
    {
        enum Window { None, Project, Scan, Photos, Outside, Plan, Above, Below, Model, Piece, Picture, Colmap, DepthModel, Connect, Settings, Shape, Print, Mission, Flight }

        readonly StudioApp app;
        readonly VisualElement root, bar, front, message;
        readonly Axes axes;
        readonly PrintCard printCard = new PrintCard();
        object? drawn;
        Window window;
        string browsing = "";
        /// Where the last model came from.
        string models = Path.Combine(Home, "Downloads");
        float messageUntil;

        public Interface(StudioApp app, VisualElement root) : base(app, true)
        {
            (this.app, this.root) = (app, root);
            root.AddToClassList("root");
            root.pickingMode = PickingMode.Ignore;
            bar = Add(root, "bar");
            Hold(bar);
            root.Add(axes = new Axes(() => app.Rig.Camera.transform.rotation, app.Rig.LookFrom, app.Rig.Turn));
            root.Add(panel);
            front = Add(root, "front");
            Hold(front);
            message = Add(root, "message");
            message.pickingMode = PickingMode.Ignore;
            message.style.display = DisplayStyle.None;
        }

        /// The pointer is over a button or a panel.
        public bool Covers(Vector2 screen)
        {
            if (root.panel == null)
                return false;
            var at = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            var hit = root.panel.Pick(at);
            return hit != null && hit != root;
        }

        public bool IsTyping => Writing(root) != null;

        /// Takes what is written in a field and gives the keys back to the rooms.
        public void Leave() => Writing(root)?.Blur();

        /// The last message, for somebody who does not see it.
        public string? Said { get; set; }
        /// The last exported 3D print file.
        public string? LastExport { get; private set; }

        /// A key of the texts.
        public override void Say(string key)
        {
            Said = key;
            message.Clear();
            message.Add(new Label(Texts.Get(key)));
            message.style.display = DisplayStyle.Flex;
            messageUntil = Time.unscaledTime + 6;
        }

        public void Update()
        {
            if (messageUntil > 0 && Time.unscaledTime > messageUntil)
            {
                message.style.display = DisplayStyle.None;
                messageUntil = 0;
            }
            // The rooms are drawn beside the panels, not behind them.
            var (all, right, top) = (root.layout, app.IsOpen ? panel.layout.width : 0, app.IsOpen ? bar.layout.height : 0);
            if (all.width > right && all.height > top)
                app.Rig.Camera.rect = new Rect(0, 0, 1 - right / all.width, 1 - top / all.height);

            axes.style.display = app.IsOpen && app.ShowsAxes ? DisplayStyle.Flex : DisplayStyle.None;
            (axes.style.top, axes.style.right) = (top + 12, right + 12);
            axes.Update();

            // The scan that the card was waiting for is there.
            var isEmpty = app.IsOpen && IsEmpty;
            if (wasEmpty && !isEmpty && window == Window.Connect)
            {
                app.Server?.ClosePairing();
                window = Window.None;
            }
            wasEmpty = isEmpty;
            var pairing = app.Server?.Pairing;
            var state = (app.IsOpen, app.Selected, app.Project, app.Rig.Walks, app.Rig.Height, window, browsing, pairing?.State, pairing?.Code, app.Busy, app.Report, app.Shown, app.Problems, app.Tape.IsOn, app.Places, app.Missing.Kind, app.Tape.IsDone ? app.Tape.Metres : null, app.View, app.Storey, app.Table.Tool, app.Table.Choice, app.Table.Corners, app.ShowsOutside, app.Shaped, app.AsksForTools, printCard.Revision, app.Left.IsThere, app.ShowsReal);
            if (IsUsed || (!changed && state.Equals(drawn)))
            {
                if (app.Busy != null && front.Q<ProgressBar>() is { } progress)
                    progress.value = app.Progress * 100;
                if (front.Q<Label>("about") is { } about && app.About is { } words)
                    about.text = words;
                return;
            }
            (drawn, changed) = (state, false);
            var (scroll, field) = (panel.scrollOffset, Writing(root)?.name);
            DrawBar();
            DrawPanel();
            DrawFront(pairing);
            panel.scrollOffset = scroll;
            WriteOn(root, field);
        }

        // Bar

        void DrawBar()
        {
            bar.Clear();
            bar.style.display = app.IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
            if (!app.IsOpen)
                return;
            Button(bar, "studio.projects", () =>
            {
                window = Window.None;
                app.Close();
            });
            var name = new Label(app.Project.Name) { name = "project" };
            name.AddToClassList("title");
            bar.Add(name);
            Button(bar, "studio.undo", app.Undo);
            Button(bar, "studio.redo", app.Redo);
            Add(bar, "space");
            if (app.Levels.Count > 0)
                Choice(bar, new[] { "plan.title", "studio.view.overview", "studio.view.walk" }, (int)app.View, i => app.Show((StudioView)i));
            else
                Choice(bar, new[] { "studio.view.overview", "studio.view.walk" }, app.Rig.Walks ? 1 : 0, i => app.Show(i == 1 ? StudioView.Walk : StudioView.Overview));
            if (app.View != StudioView.Plan && app.CanShowReal)
                Button(bar, "real.title", () => _ = app.ShowReal(!app.ShowsReal)).EnableInClassList("main", app.ShowsReal);
            if (app.View != StudioView.Plan)
                Button(bar, "measure.title", ToggleTape).EnableInClassList("main", app.Tape.IsOn);
            Add(bar, "space");
            if (!IsEmpty || app.SelectedFurniture != null)
                Button(bar, "print.title", () =>
                {
                    printCard.Open(app);
                    window = Window.Print;
                });
            Button(bar, "studio.connect", () =>
            {
                app.Server!.OpenPairing();
                window = Window.Connect;
            });
            Button(bar, "settings.title", () => window = Window.Settings);
        }

        // Panel

        protected override Action AddFurniture => () => Browse(Window.Model, Directory.Exists(models) ? models : Home);

        protected override Action AddOutside => () => Browse(Window.Outside, Directory.Exists(Pictures) ? Pictures : Home);

        protected override Action PlanFlight => () =>
        {
            flight = null;
            window = Window.Flight;
        };

        protected override string OutsideHelp => "outside.help.studio";

        protected override Action AddPicture => () => Browse(Window.Picture, Directory.Exists(models) ? models : Home);

        void DrawPanel()
        {
            panel.Clear();
            panel.style.display = app.IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
            if (!app.IsOpen)
                return;
            if (app.View == StudioView.Plan)
            {
                DrawPlan();
                return;
            }
            if (app.Rig.Walks && app.Selected == null && !app.Tape.IsOn && !app.Places)
            {
                Title(Texts.Get("headset.eye"));
                Choice(panel, new[] { "studio.eye.standing", "studio.eye.sitting", "studio.eye.child" }, (int)app.Rig.Height, i =>
                {
                    app.Rig.Height = (EyeHeight)i;
                    app.Rig.Place();
                });
                Add(panel, "gap");
            }
            if (app.Selected == null && !app.Tape.IsOn && !app.Places)
                DrawStoreys();
            if (app.ShowsReal && app.Selected == null && !app.Tape.IsOn)
            {
                Title(Texts.Get("real.title"));
                Help("real.help");
                Button(panel, "real.change", () => _ = app.ShowReal(false)).AddToClassList("main");
                return;
            }
            if (IsEmpty && app.Selected == null)
            {
                Title(Texts.Get("studio.scan.empty"));
                Button(panel, "studio.scan", () =>
                {
                    app.Server!.OpenPairing();
                    window = Window.Connect;
                }).AddToClassList("main");
                Add(panel, "gap");
            }
            DrawSelection(app.Rig.Walks ? "studio.help.walk" : "studio.help.overview");
        }

        void DrawPlan()
        {
            var table = app.Table;
            Title(Texts.Get("plan.title"));
            DrawStoreys();
            Tools(PlanTool.Change, PlanTool.Scale, PlanTool.Room);
            Tools(PlanTool.Door, PlanTool.Window, PlanTool.Passage);
            if (app.Levels.Count > 1 && table.Plan != null)
                Tools(PlanTool.Move);
            Add(panel, "gap");
            if (table.Tool == PlanTool.Scale)
            {
                if (app.Tape.IsDone)
                    DrawRealLength();
                Help("plan.scale.help");
                if (table.IsEmpty && table.Plan != null)
                    Buttons(("plan.turn", app.TurnPlan));
            }
            else if (table.Tool == PlanTool.Room)
            {
                Metres("size.height", table.Height, 1, 10, v => table.Height = v);
                Help("plan.room.help");
                if (table.Corners > 2)
                    Buttons(("plan.room.close", table.CloseRoom));
                if (table.Corners > 0)
                    Buttons(("plan.corner.back", () => table.StepBack()));
            }
            else if (table.Tool == PlanTool.Move)
                Help("plan.move.help");
            else if (table.Tool != PlanTool.Change)
                Help(table.Tool == PlanTool.Door ? "plan.door.help" : "plan.opening.help");
            else if (table.ChosenOpening is { } opening)
            {
                Subtitle(opening.Kind switch { OpeningKind.Door => "plan.tool.door", OpeningKind.Window => "plan.tool.window", _ => "plan.tool.passage" });
                Metres("size.width", opening.Width, 0.2, 20, v => table.ChangeOpening(o => o with { Width = v, Offset = Math.Max(0, o.Offset + (o.Width - v) / 2) }));
                Metres("size.height", opening.Height, 0.2, 10, v => table.ChangeOpening(o => o with { Height = v }));
                if (opening.Kind == OpeningKind.Window)
                    Metres("plan.sill", opening.Sill, 0, 10, v => table.ChangeOpening(o => o with { Sill = v }));
                if (opening.Kind == OpeningKind.Door)
                    Buttons(("plan.door.hinge", () => table.ChangeOpening(o => o with { Hinge = o.Hinge == Hinge.Start ? Hinge.End : Hinge.Start })),
                        ("plan.door.side", () => table.ChangeOpening(o => o with { OpensInward = !o.OpensInward })));
                Buttons(("scan.delete", app.Delete));
            }
            else if (table.ChosenCorner != null)
            {
                Subtitle("plan.corner");
                Help("plan.corner.help");
                Buttons(("scan.delete", app.Delete));
            }
            else if (table.ChosenWall is { } wall)
            {
                Subtitle("plan.wall");
                Metres("plan.wall.length", Tracing.Distance(wall.Start, wall.End), 0.05, 100, table.SetLength);
                Help("plan.wall.help");
                if (Tracing.IsSide(table.ChosenRoom!, wall))
                    Buttons(("plan.corner.add", table.AddCorner), ("scan.delete", app.Delete));
                else
                    Buttons(("scan.delete", app.Delete));
            }
            else if (table.Choice is { Wall: < 0, Corner: null } && table.ChosenRoom is { } room)
            {
                Subtitle("plan.tool.room");
                Entered(Field(panel, "plan.name", room.Name), text =>
                {
                    table.ChangeRoom(r => r with { Name = text.Trim() });
                    return true;
                });
                Metres("size.height", room.Height, 1, 10, v => table.ChangeRoom(r => Tracing.WithHeight(r, v)));
                panel.Add(new Label(Texts.Get("plan.area", ("area", Texts.ShowArea(Tracing.Area(room.Floor))))));
                Buttons(("scan.delete", app.Delete));
            }
            else
            {
                Help("plan.change.help");
                Subtitle("storey.title");
                var storey = table.Storey;
                if (storey > 0)
                    Metres("storey.height", app.Levels[storey] - app.Levels[storey - 1], 1, 20, v => app.Do(p => Storeys.Lift(p, storey, v - (app.Levels[storey] - app.Levels[storey - 1]))));
                Buttons(("storey.above", () => Browse(Window.Above, Plans)), ("storey.below", () => Browse(Window.Below, Plans)));
                if (table.IsEmpty && app.Levels.Count > 1)
                    Buttons(("storey.delete", app.DeleteStorey));
            }

            void Tools(params PlanTool[] tools) =>
                Choice(panel, tools.Select(t => "plan.tool." + t.ToString().ToLowerInvariant()).ToArray(), Array.IndexOf(tools, table.Tool), i => table.Tool = tools[i]);

            void Metres(string key, double value, double least, double most, Action<double> take) =>
                Entered(Field(panel, key, Texts.Show(value)), text =>
                {
                    if (!Core.Length.TryRead(text, Texts.Units, out var wanted) || wanted < least || wanted > most)
                        return false;
                    take(wanted);
                    return true;
                });
        }

        // In front

        void DrawFront(Pairing? pairing)
        {
            front.Clear();
            if (app.AsksForTools)
            {
                var card = Card("photos.start");
                card.Add(new Label(Texts.Get("photos.tools.ask", ("size", PhotoTools.Megabytes))));
                var row = Add(card, "row");
                Button(row, "photos.tools.later", () => app.AnswerTools(false));
                Button(row, "shape.load", () => app.AnswerTools(true)).AddToClassList("main");
            }
            else if (app.Busy != null)
            {
                var card = Card(null);
                card.Add(new Label(Texts.Get(app.Busy)));
                if (app.Progress >= 0)
                    card.Add(new ProgressBar { value = app.Progress * 100 });
                if (app.About != null)
                {
                    var about = new Label(app.About) { name = "about" };
                    about.AddToClassList("help");
                    card.Add(about);
                }
                if (app.CanCancel)
                    Button(card, "photos.stop", app.StopPhotos);
            }
            else if (app.Report is { } report)
                DrawReport(report);
            else if (app.Shown is { } sheet)
                DrawSheet(sheet);
            else if (window == Window.Settings)
            {
                var card = Card("settings.title");
                var all = new ScrollView();
                all.AddToClassList("settings");
                card.Add(all);
                DrawSettings(all);
                DrawAssistant(all);
                DrawTools(all);
                Button(card, "settings.done", () => window = Window.None);
            }
            else if (window == Window.Shape && app.SelectedFurniture is { } flat)
            {
                var card = Card("shape.make");
                card.Add(new Label(Texts.Get("shape.ask", ("size", Shapes.Megabytes))));
                var row = Add(card, "row");
                Button(row, "scan.close", () => window = Window.None);
                Button(row, "shape.load", () =>
                {
                    window = Window.None;
                    _ = app.Shape(flat.Id);
                }).AddToClassList("main");
            }
            else if (window == Window.Print && app.IsOpen)
            {
                var card = Card("print.title");
                printCard.Draw(card, app, "print.save", (build, options, fileName) =>
                {
                    try
                    {
                        var path = Path.Combine(StudioApp.Projects, "3D-Print", fileName);
                        build.Save(path, options.Format);
                        LastExport = path;
                        window = Window.None;
                        Say("print.saved");
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
                    {
                        window = Window.None;
                        Say("print.failed");
                    }
                }, () => window = Window.None);
            }
            else if (window == Window.Flight && app.IsOpen)
                DrawFlight(Card("flight.title"));
            else if (window == Window.Connect && app.IsOpen)
                DrawConnect(pairing);
            else if (IsBrowsing)
                DrawFolders();
            else if (window == Window.Piece && app.IsOpen)
                DrawPiece(Card("furniture.add"), () => window = Window.None);
            else if (!app.IsOpen)
            {
                var card = Card(null);
                Add(card, "logo");
                var name = new Label("Vistara");
                name.AddToClassList("name");
                card.Add(name);
                var scan = Button(card, "studio.scan", () =>
                {
                    if (!app.Create(Texts.Get("studio.scan.name")))
                        return;
                    app.Server!.OpenPairing();
                    window = Window.Connect;
                });
                var open = Button(card, "studio.open", () => Browse(Window.Project, Directory.Exists(StudioApp.Projects) ? StudioApp.Projects : Home));
                // Whoever comes back mostly goes on with what is there.
                (Directory.Exists(StudioApp.Projects) && Directory.EnumerateDirectories(StudioApp.Projects).Any(StudioApp.IsProject) ? open : scan).AddToClassList("main");
                Button(card, "photos.start", () => Browse(Window.Photos, Directory.Exists(Pictures) ? Pictures : Home));
                Button(card, "plan.start", () => Browse(Window.Plan, Plans));
                Button(card, "studio.import", () => Browse(Window.Scan, Home));
                Button(card, "settings.title", () => window = Window.Settings);
            }
            front.pickingMode = front.childCount > 0 ? PickingMode.Position : PickingMode.Ignore;
            front.EnableInClassList("open", front.childCount > 0);
        }

        protected override void DrawLeft()
        {
            if (app.Left.IsThere)
                Help("pieces.left");
        }

        protected override void DrawShape(Furniture piece)
        {
            if (app.CanCut(piece))
            {
                Button(panel, "pieces.cut", () => _ = app.Cut(piece.Id)).AddToClassList("main");
                Help("pieces.cut.help");
                return;
            }
            if (piece.Photo == null || !Shapes.IsPossible)
                return;
            if (app.IsShaping(piece.Id))
                Help("shape.working");
            else
                Button(panel, "shape.make", () =>
                {
                    if (Shapes.IsReady)
                        _ = app.Shape(piece.Id);
                    else
                        window = Window.Shape;
                });
        }

        bool wasEmpty;
        /// A new home that waits for its scan.
        bool IsEmpty => app.Project.Rooms.Count == 0 && app.Project.Plans.Count == 0;

        void DrawConnect(Pairing? pairing)
        {
            var card = Card(IsEmpty ? "studio.scan" : "studio.connect");
            if (pairing == null)
            {
                if (IsEmpty)
                    foreach (var step in new[] { "studio.scan.phone", "studio.scan.send" })
                        card.Add(new Label(Texts.Get(step)));
                card.Add(new Label(Texts.Get(IsEmpty ? "studio.scan.compare" : "studio.connect.hint", ("address", $"{Address()}:{app.Server!.Port}"))));
                if (OwnHeadset.IsPossible && !IsEmpty)
                {
                    card.Add(new Label(Texts.Get("studio.vr.hint")));
                    Button(card, "studio.vr", () =>
                    {
                        Close();
                        app.ToHeadset();
                    }).SetEnabled(!app.IsInHeadset);
                }
                Button(card, "scan.close", Close);
                return;
            }
            switch (pairing.State)
            {
                case PairingState.Paired:
                    card.Add(new Label(Texts.Get(IsEmpty ? "studio.scan.arrives" : "studio.connect.done")));
                    Button(card, "settings.done", Close);
                    break;
                case PairingState.Failed:
                    card.Add(new Label(Texts.Get("studio.connect.failed")));
                    Button(card, "scan.close", Close);
                    break;
                default:
                    card.Add(new Label(Texts.Get("studio.connect.compare")));
                    var code = new Label(pairing.Code);
                    code.AddToClassList("code");
                    card.Add(code);
                    if (pairing.State == PairingState.Comparing)
                    {
                        Button(card, "studio.connect.yes", () => pairing.Answer(true)).AddToClassList("main");
                        Button(card, "studio.connect.no", () => pairing.Answer(false));
                    }
                    else
                        card.Add(new Label(Texts.Get("studio.connect.waiting")));
                    break;
            }

            void Close()
            {
                app.Server?.ClosePairing();
                window = Window.None;
            }
        }

        /// To type it on a device that does not find the Studio.
        static string Address() => NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))?.ToString() ?? "?";

        /// Lets AI programs on this computer build in the open project.
        void DrawAssistant(VisualElement card)
        {
            card.Add(new Label(Texts.Get("assistant.title")));
            Choice(card, new[] { "assistant.off", "assistant.on" }, app.Assistant != null ? 1 : 0, i => app.LetAssistant(i == 1));
            if (!(app.Assistant is { } door))
                return;
            card.Add(new Label(Texts.Get("assistant.help")));
            Button(card, "assistant.copy.claude", () => Copy(door.ForClaude));
            Button(card, "assistant.copy.other", () => Copy(door.ForOthers));

            void Copy(string text)
            {
                GUIUtility.systemCopyBuffer = text;
                Say("assistant.copied");
            }
        }

        /// Programs of others that turn photos into rooms. The Studio loads them when they are needed, or the user chooses own ones.
        void DrawTools(VisualElement card)
        {
            card.Add(new Label(Texts.Get("photos.tools")));
            Tool("photos.colmap", PhotoScan.Colmap, PhotoTools.ColmapPath != "", Window.Colmap);
            Tool("photos.depth_model", PhotoScan.DepthModel, PhotoTools.DepthPath != "", Window.DepthModel);

            void Tool(string key, string path, bool isLoaded, Window choose)
            {
                var row = Add(card, "row");
                Button(row, key, () => Browse(choose, File.Exists(path) ? Path.GetDirectoryName(path)! : Path.Combine(Home, "Downloads")))
                    .text = $"{Texts.Get(key)}: {(File.Exists(path) ? Path.GetFileName(path) : Texts.Get(isLoaded ? "photos.tools.loaded" : "photos.tools.choose"))}";
            }
        }

        void DrawSheet(StudioApp.Sheet sheet)
        {
            var card = Card("plan.page.title");
            var picture = new Image { image = sheet.Look, scaleMode = ScaleMode.ScaleToFit };
            picture.AddToClassList("photo");
            picture.AddToClassList("sheet");
            card.Add(picture);
            card.Add(new Label(Texts.Get("plan.page", ("page", sheet.Page.ToString(Texts.Culture)), ("pages", sheet.Pages.ToString(Texts.Culture)))));
            var turn = Add(card, "row");
            Button(turn, "plan.page.back", () => _ = app.FromPlan(sheet.File, sheet.Page - 1, sheet.Below)).SetEnabled(sheet.Page > 1);
            Button(turn, "plan.page.next", () => _ = app.FromPlan(sheet.File, sheet.Page + 1, sheet.Below)).SetEnabled(sheet.Page < sheet.Pages);
            var row = Add(card, "row");
            Button(row, "scan.close", app.CloseSheet);
            Button(row, "plan.page.use", () => app.UseSheet()).AddToClassList("main");
        }

        void DrawReport(PhotoReport report)
        {
            var card = Card(report.Failed == null ? "photos.done" : "photos.failed");
            if (report.Failed != null)
                card.Add(new Label(Texts.Get("photos.failed." + report.Failed, ("photo", report.Detail))));
            else
            {
                card.Add(new Label(Texts.Get("photos.used", ("count", report.Placed.ToString(Texts.Culture)), ("all", report.Photos.ToString(Texts.Culture)))));
                card.Add(new Label(Texts.Get("photos.scale." + report.Scale)));
            }
            foreach (var advice in report.Advice)
                card.Add(new Label(Texts.Get("photos.advice." + advice)));
            if (report.Left.Length > 0)
            {
                var list = new ScrollView();
                list.AddToClassList("left");
                foreach (var (photo, reason, near) in report.Left)
                    list.Add(new Label($"{photo}: {Texts.Get("photos.left." + reason, ("photo", near))}"));
                card.Add(list);
            }
            if (report.Failed == "no_colmap" || report.Failed == "no_dense" || report.Failed == "no_depth_model")
                Button(card, "settings.title", () => (app.Report, window) = (null, Window.Settings)).AddToClassList("main");
            Button(card, "settings.done", () => app.Report = null);
        }

        static readonly string[] PictureEndings = { ".png", ".jpg", ".jpeg", ".webp" };
        static readonly string[] PlanEndings = PictureEndings.Concat(new[] { ".pdf", ".dxf" }).ToArray();

        /// Files or folders that were dropped on the window: whatever they are, as if they were chosen in the dialog for it.
        public async void Drop(string[] paths)
        {
            if (paths.Length == 0)
                return;
            if (app.Busy != null)
            {
                Say("drop.busy");
                return;
            }
            var pieces = paths.Where(p => Ends(p, ".glb")).ToArray();
            if (app.IsOpen && pieces.Length > 0)
            {
                window = Window.None;
                foreach (var piece in pieces)
                    await app.Add(piece);
                return;
            }
            // The file that makes a folder a project or a scan stands for it.
            var path = Path.GetFileName(paths[0]) is "project.json" or "scan.json" ? Path.GetDirectoryName(paths[0])! : paths[0];
            if (StudioApp.IsProject(path))
            {
                window = Window.None;
                app.Open(path);
            }
            else if (StudioApp.IsScan(path) && !app.IsOpen)
            {
                window = Window.None;
                _ = app.New(path);
            }
            else if (Directory.Exists(path) && !app.IsOpen)
                // Rooms from photos take long, so this asks first.
                Browse(Window.Photos, path);
            else if (((!app.IsOpen || app.View == StudioView.Plan) && PlanEndings.Any(e => Ends(path, e))) || (!app.IsOpen && Ends(path, ".ifc")))
            {
                window = Window.None;
                _ = app.FromPlan(path);
            }
            else if (PictureEndings.Any(e => Ends(path, e)))
            {
                window = Window.None;
                if (app.SelectedRoom != null)
                    app.CoverWith(path);
                else if (BeginPiece(path))
                    window = Window.Piece;
            }
            else
                Say(app.IsOpen ? "drop.unknown" : "drop.closed");

            static bool Ends(string path, string ending) => path.EndsWith(ending, StringComparison.OrdinalIgnoreCase);
        }

        async void FromLink(Uri link)
        {
            window = Window.None;
            if (!(await app.FromLink(link) is { } found))
                return;
            if (found.IsModel)
                await app.Add(found.File, found.Name);
            else if (BeginPiece(found.File, found.Name, found.Size))
                window = Window.Piece;
        }

        static string Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        /// Where the last plan came from.
        string? plans;
        string Plans => plans ?? (Directory.Exists(Pictures) ? Pictures : Home);
        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        static bool IsPlan(Window what) => what == Window.Plan || what == Window.Above || what == Window.Below;

        void Browse(Window what, string path) => (window, browsing) = (what, path);

        bool IsBrowsing => window == Window.Project || window == Window.Scan || window == Window.Photos || window == Window.Plan || window == Window.Colmap || window == Window.DepthModel || ((window == Window.Model || window == Window.Picture || window == Window.Above || window == Window.Below || window == Window.Outside || window == Window.Mission) && app.IsOpen);

        void DrawFolders()
        {
            var what = window;
            // The ends of the names of what is looked for. Null if it is a folder.
            var endings = what switch
            {
                Window.Model => PictureEndings.Append(".glb").ToArray(),
                Window.Plan => PlanEndings.Append(".ifc").ToArray(),
                Window.Above or Window.Below => PlanEndings,
                Window.Picture => PictureEndings,
                Window.DepthModel => new[] { ".onnx" },
                Window.Mission => new[] { ".kmz" },
                Window.Colmap => new[] { PhotoScan.ColmapName },
                _ => null,
            };
            var card = Card(what switch
            {
                Window.Model => "furniture.add",
                Window.Scan => "studio.import",
                Window.Photos => "photos.start",
                Window.Outside => "outside.add",
                Window.Plan => "plan.start",
                Window.Above => "storey.above",
                Window.Below => "storey.below",
                Window.Picture => "cover.picture",
                Window.Colmap => "photos.colmap",
                Window.DepthModel => "photos.depth_model",
                Window.Mission => "flight.open",
                _ => "studio.open",
            });
            card.AddToClassList("folders");
            if (what == Window.Outside)
                card.Add(new Label(Texts.Get("outside.hint")));
            if (what == Window.Photos || what == Window.Colmap || what == Window.DepthModel)
                card.Add(new Label(Texts.Get(what == Window.Photos ? "photos.hint" : what == Window.Colmap ? "photos.colmap.hint" : "photos.depth_model.hint")));
            if (IsPlan(what) || what == Window.Model || what == Window.Picture)
                card.Add(new Label(Texts.Get(what switch { Window.Model => "furniture.add.hint", Window.Picture => "cover.picture.hint", Window.Plan => "plan.hint", _ => "storey.hint" })));
            if (what == Window.Model)
            {
                var link = Add(card, "row");
                var address = Field(link, "shop.link", "");
                address.AddToClassList("path");
                Entered(address, text =>
                {
                    if (!(WebLink.Read(text) is { } to))
                        return false;
                    FromLink(to);
                    return true;
                });
                // Whoever clicks it leaves the field, and that starts it.
                Button(link, "shop.load", () => address.Focus());
            }
            var row = Add(card, "row");
            Button(row, "studio.folder.up", () => browsing = Directory.GetParent(browsing)?.FullName ?? "");
            var path = new TextField { value = browsing };
            path.AddToClassList("path");
            Entered(path, text =>
            {
                if (!Directory.Exists(text) && !(endings != null && File.Exists(text)))
                    return false;
                Go(text);
                return true;
            });
            row.Add(path);
            var list = new ScrollView();
            list.AddToClassList("list");
            card.Add(list);
            foreach (var folder in endings != null ? Folders().Concat(Files()) : Folders())
            {
                var fits = endings != null ? File.Exists(folder) : what == Window.Scan || what == Window.Outside ? StudioApp.IsScan(folder) : what == Window.Project && StudioApp.IsProject(folder);
                var name = System.IO.Path.GetFileName(folder.TrimEnd('/', '\\'));
                var entry = new Button(() => Go(folder)) { text = name == "" ? folder : name };
                entry.AddToClassList("folder");
                entry.EnableInClassList("fits", fits);
                list.Add(entry);
            }
            var photos = what == Window.Photos || what == Window.Outside ? Photos() : 0;
            if (list.childCount == 0 && photos == 0)
                list.Add(new Label(Texts.Get(what == Window.Model ? "furniture.add.empty" : IsPlan(what) || what == Window.Picture ? "plan.empty" : "studio.folder.empty")));
            if (photos > 0)
            {
                var use = Button(card, "photos.use", () =>
                {
                    window = Window.None;
                    _ = what == Window.Outside ? app.OutsideFrom(browsing) : app.FromPhotos(browsing);
                });
                use.text = Texts.Get("photos.use", ("count", photos.ToString(Texts.Culture)));
                use.AddToClassList("main");
            }
            Button(card, "scan.close", () => window = what == Window.Colmap || what == Window.DepthModel ? Window.Settings : Window.None);

            void Go(string folder)
            {
                if (what == Window.Mission && File.Exists(folder))
                {
                    window = Window.Flight;
                    OpenFlight(folder);
                }
                else if (endings != null && File.Exists(folder))
                {
                    window = what == Window.Model || IsPlan(what) || what == Window.Picture ? Window.None : Window.Settings;
                    if (what == Window.Colmap)
                        PhotoScan.Colmap = folder;
                    else if (what == Window.DepthModel)
                        PhotoScan.DepthModel = folder;
                    else if (IsPlan(what))
                    {
                        plans = Path.GetDirectoryName(folder);
                        _ = app.FromPlan(folder, 1, what == Window.Below);
                    }
                    else if (what == Window.Picture)
                    {
                        models = Path.GetDirectoryName(folder)!;
                        app.CoverWith(folder);
                    }
                    else
                    {
                        models = Path.GetDirectoryName(folder)!;
                        if (PictureEndings.Any(e => folder.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                            window = BeginPiece(folder) ? Window.Piece : Window.None;
                        else
                            _ = app.Add(folder);
                    }
                }
                else if (what == Window.Scan && StudioApp.IsScan(folder))
                {
                    window = Window.None;
                    _ = app.New(folder);
                }
                else if (what == Window.Outside && StudioApp.IsScan(folder))
                {
                    window = Window.None;
                    _ = app.OutsideFrom(folder);
                }
                else if (what == Window.Project && StudioApp.IsProject(folder))
                {
                    window = Window.None;
                    app.Open(folder);
                }
                else
                    browsing = folder;
            }

            int Photos()
            {
                try
                {
                    return browsing == "" ? 0 : PhotoScan.In(browsing).Length;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return 0;
                }
            }
            IEnumerable<string> Files()
            {
                try
                {
                    return browsing == "" ? Array.Empty<string>() : Directory.GetFiles(browsing).Where(f => endings!.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToArray();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return Array.Empty<string>();
                }
            }

            IEnumerable<string> Folders()
            {
                if (browsing == "")
                    return DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.RootDirectory.FullName).ToArray();
                try
                {
                    return new DirectoryInfo(browsing).EnumerateDirectories().Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !d.Name.StartsWith("."))
                        .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => d.FullName).ToArray();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return Array.Empty<string>();
                }
            }
        }

        VisualElement Card(string? title)
        {
            var card = Add(front, "card");
            if (title != null)
                card.Add(Heading(Texts.Get(title)));
            return card;
        }
    }
}
