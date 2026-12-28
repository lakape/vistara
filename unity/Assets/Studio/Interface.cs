using System;
using System.Collections.Generic;
using System.Globalization;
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
    public sealed class Interface
    {
        static readonly string[] Paints =
        {
            "#f4f2ee", "#e6dfd3", "#d9c7ae", "#c98f6b", "#a9b8a0", "#6f8574", "#9fb4c4", "#4f6d86", "#d9b7b0", "#a65f56", "#5b5a5e", "#2f3136",
        };

        enum Window { None, Project, Scan, Connect, Settings }

        readonly StudioApp app;
        readonly VisualElement root, bar, panel, front, message;
        object? drawn;
        Window window;
        string browsing = "";
        bool sliding, changed, keepsShape = true;
        float messageUntil;

        public Interface(StudioApp app, VisualElement root)
        {
            (this.app, this.root) = (app, root);
            root.AddToClassList("root");
            root.pickingMode = PickingMode.Ignore;
            bar = Add(root, "bar");
            panel = new ScrollView { name = "panel" };
            panel.AddToClassList("panel");
            root.Add(panel);
            front = Add(root, "front");
            message = Add(root, "message");
            message.pickingMode = PickingMode.Ignore;
            message.style.display = DisplayStyle.None;
            Texts.Changed += () => changed = true;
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

        public bool IsTyping => root.panel?.focusController.focusedElement is VisualElement e && (e is TextField || e.GetFirstAncestorOfType<TextField>() != null);

        /// A key of the texts.
        public void Say(string key)
        {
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

            var pairing = app.Server?.Pairing;
            var state = (app.IsOpen, app.Selected, app.Project, app.Rig.Walks, app.Rig.Height, window, browsing, pairing?.State, pairing?.Code, app.Busy);
            // A slider or field that is in use must not be replaced under the hand of the user.
            if (sliding || app.HasPreview || (!changed && state.Equals(drawn)))
            {
                if (app.Busy != null && front.Q<ProgressBar>() is { } progress)
                    progress.value = app.Progress * 100;
                return;
            }
            (drawn, changed) = (state, false);
            var scroll = ((ScrollView)panel).scrollOffset;
            DrawBar();
            DrawPanel();
            DrawFront(pairing);
            ((ScrollView)panel).scrollOffset = scroll;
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
            Choice(bar, new[] { "studio.view.overview", "studio.view.walk" }, app.Rig.Walks ? 1 : 0, i => app.Rig.Walk(i == 1));
            if (app.Rig.Walks)
                Choice(bar, new[] { "studio.eye.standing", "studio.eye.sitting", "studio.eye.child" }, (int)app.Rig.Height, i =>
                {
                    app.Rig.Height = (EyeHeight)i;
                    app.Rig.Place();
                });
            Add(bar, "space");
            Button(bar, "studio.connect", () =>
            {
                app.Server!.OpenPairing();
                window = Window.Connect;
            });
            Button(bar, "settings.title", () => window = Window.Settings);
        }

        // Panel

        void DrawPanel()
        {
            panel.Clear();
            panel.style.display = app.IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
            if (!app.IsOpen)
                return;
            if (app.SelectedFurniture is { } piece)
                DrawFurniture(piece);
            else if (app.SelectedLight is { } lamp)
            {
                Title(lamp.Name != "" ? lamp.Name : Texts.Get("light.title"));
                DrawLamp(lamp);
                Buttons(("scan.delete", app.Delete));
            }
            else if (app.SelectedRoom is { } room)
                DrawSurface(room, app.Selected!);
            else
                DrawHome();
        }

        void DrawFurniture(Furniture piece)
        {
            Title(Texts.NameOf(piece));
            if (!piece.HasOriginalSize)
            {
                var hint = Add(panel, "hint");
                var o = piece.OriginalSize;
                hint.Add(new Label(Texts.Get("size.differs", ("original", $"{Texts.Show(o.X)} × {Texts.Show(o.Z)} × {Texts.Show(o.Y)}"))));
                Button(hint, "size.reset", () => app.Do(app.Piece(piece.Id, f => f.ResetSize())));
                Button(hint, "size.set_original", () => app.Do(app.Piece(piece.Id, f => f.SetSizeAsOriginal())));
            }
            Size("size.width", piece.Size.X, (s, v) => new Vec3(v, s.Y, s.Z));
            Size("size.depth", piece.Size.Z, (s, v) => new Vec3(s.X, s.Y, v));
            Size("size.height", piece.Size.Y, (s, v) => new Vec3(s.X, v, s.Z));
            var shape = new Toggle(Texts.Get("size.proportions")) { value = keepsShape };
            shape.RegisterValueChangedCallback(e => keepsShape = e.newValue);
            panel.Add(shape);

            var forward = piece.Rotation.ToUnity() * Vector3.forward;
            var turn = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360);
            Slider("furniture.turn", 0, 359, Mathf.Repeat(Mathf.Round(turn), 360), v => v.ToString("0") + "°",
                v => app.Piece(piece.Id, f => f with { Rotation = Hands.Turned(f.Rotation, v - turn) }));
            Buttons(("furniture.duplicate", app.Duplicate), ("scan.delete", app.Delete));
            if (app.SelectedLight is { } lamp)
            {
                Subtitle("light.title");
                DrawLamp(lamp);
            }

            void Size(string key, double metres, Func<Vec3, double, Vec3> with)
            {
                var field = Field(panel, key, Texts.Show(metres));
                Entered(field, text =>
                {
                    if (!Core.Length.TryRead(text, Texts.Units, out var wanted) || wanted < 0.01 || wanted > 20)
                        return false;
                    app.Do(app.Piece(piece.Id, f =>
                    {
                        var k = wanted / metres;
                        return Math.Abs(k - 1) < 1e-6 ? f : f.Resize(keepsShape ? new Vec3(f.Size.X * k, f.Size.Y * k, f.Size.Z * k) : with(f.Size, wanted));
                    }));
                    return true;
                });
            }
        }

        void DrawLamp(Core.Light lamp)
        {
            var on = new Toggle(Texts.Get("light.on")) { value = lamp.On };
            on.RegisterValueChangedCallback(e => app.Do(app.Lamp(lamp.Id, l => l with { On = e.newValue })));
            panel.Add(on);
            Slider("light.brightness", 50, 4000, (float)lamp.Lumen, v => $"{v.ToString("0", Texts.Culture)} lm", v => app.Lamp(lamp.Id, l => l with { Lumen = Math.Round(v / 10) * 10 }));
            Slider("light.warmth", 1800, 6500, (float)lamp.Kelvin, v => $"{v.ToString("0", Texts.Culture)} K", v => app.Lamp(lamp.Id, l => l with { Kelvin = Math.Round(v / 50) * 50 }));
        }

        void DrawSurface(Room room, Selection s)
        {
            var id = s.Area switch { PaintArea.Floor => room.FloorMaterial, PaintArea.Ceiling => room.CeilingMaterial, _ => room.Walls[s.Wall].Material };
            var color = app.Project.Materials.FirstOrDefault(m => m.Id == id)?.Color ?? "#ffffff";
            Title(Texts.Get(s.Area switch { PaintArea.Floor => "paint.floor", PaintArea.Ceiling => "paint.ceiling", _ => "paint.wall" }));
            if (room.Name != "")
                panel.Add(new Label(room.Name));
            var swatches = Add(panel, "swatches");
            foreach (var paint in Paints)
            {
                var swatch = new Button(() => app.Paint(s.Area, paint)) { tooltip = paint };
                swatch.AddToClassList("swatch");
                swatch.EnableInClassList("chosen", paint == color);
                swatch.style.backgroundColor = ProjectView.Parse(paint);
                swatches.Add(swatch);
            }
            Entered(Field(panel, "paint.color", color), text =>
            {
                var wanted = "#" + text.Trim().TrimStart('#').ToLowerInvariant();
                if (wanted.Length != 7 || !wanted.Skip(1).All(Uri.IsHexDigit))
                    return false;
                app.Paint(s.Area, wanted);
                return true;
            });
            if (s.Area == PaintArea.Wall)
                Buttons(("paint.walls", () => app.Paint(PaintArea.Walls, color)));
        }

        void DrawHome()
        {
            Title(Texts.Get("daylight.title"));
            var time = DateTime.ParseExact(app.Project.Daylight.Time, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            static string Write(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            Slider("daylight.time", 0, 1435, time.Hour * 60 + time.Minute, v => time.Date.AddMinutes(Five(v)).ToString("t", Texts.Culture),
                v => app.Day(d => d with { Time = Write(time.Date.AddMinutes(Five(v))) }));
            Slider("daylight.date", 1, 365, time.DayOfYear, v => new DateTime(time.Year, 1, 1).AddDays((int)v - 1).ToString("M", Texts.Culture),
                v => app.Day(d => d with { Time = Write(new DateTime(time.Year, 1, 1).AddDays((int)v - 1) + time.TimeOfDay) }));
            Slider("daylight.latitude", -66, 66, app.Project.Daylight.Latitude, v => $"{Mathf.Abs(Mathf.Round(v))}° {(v < 0 ? "S" : "N")}",
                v => app.Day(d => d with { Latitude = Mathf.RoundToInt(v) }));
            Slider("daylight.north", 0, 359, (float)((app.Project.Daylight.North % 360 + 360) % 360), v => v.ToString("0") + "°",
                v => app.Day(d => d with { North = Mathf.Round(v) }));
            Buttons(("light.add", app.AddLamp));
            var help = new Label(Texts.Get(app.Rig.Walks ? "studio.help.walk" : "studio.help.overview"));
            help.AddToClassList("help");
            panel.Add(help);
        }

        static int Five(float minutes) => Mathf.RoundToInt(minutes / 5) * 5;

        // In front

        void DrawFront(Pairing? pairing)
        {
            front.Clear();
            if (app.Busy != null)
            {
                var card = Card(null);
                card.Add(new Label(Texts.Get(app.Busy)));
                card.Add(new ProgressBar { value = app.Progress * 100 });
            }
            else if (window == Window.Settings)
            {
                var card = Card("settings.title");
                card.Add(new Label(Texts.Get("settings.language")));
                Choice(card, new[] { "English", "Deutsch" }, (int)Texts.Language, i => Texts.Set((Language)i, Texts.Units));
                card.Add(new Label(Texts.Get("settings.units")));
                Choice(card, new[] { "settings.units.metric", "settings.units.imperial" }, (int)Texts.Units, i => Texts.Set(Texts.Language, (Units)i));
                Button(card, "settings.done", () => window = Window.None);
            }
            else if (window == Window.Connect && app.IsOpen)
                DrawConnect(pairing);
            else if (window == Window.Project || window == Window.Scan)
                DrawFolders();
            else if (!app.IsOpen)
            {
                var card = Card(null);
                var name = new Label("Vistara");
                name.AddToClassList("name");
                card.Add(name);
                Button(card, "studio.open", () => Browse(Window.Project, Directory.Exists(StudioApp.Projects) ? StudioApp.Projects : Home)).AddToClassList("main");
                Button(card, "studio.import", () => Browse(Window.Scan, Home));
                Button(card, "settings.title", () => window = Window.Settings);
            }
            front.pickingMode = front.childCount > 0 ? PickingMode.Position : PickingMode.Ignore;
            front.EnableInClassList("open", front.childCount > 0);
        }

        void DrawConnect(Pairing? pairing)
        {
            var card = Card("studio.connect");
            if (pairing == null)
            {
                card.Add(new Label(Texts.Get("studio.connect.hint", ("address", $"{Address()}:{app.Server!.Port}"))));
                Button(card, "scan.close", Close);
                return;
            }
            switch (pairing.State)
            {
                case PairingState.Paired:
                    card.Add(new Label(Texts.Get("studio.connect.done")));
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

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        void Browse(Window what, string path) => (window, browsing) = (what, path);

        void DrawFolders()
        {
            var isScan = window == Window.Scan;
            var card = Card(isScan ? "studio.import" : "studio.open");
            card.AddToClassList("folders");
            var row = Add(card, "row");
            Button(row, "studio.folder.up", () => browsing = Directory.GetParent(browsing)?.FullName ?? "");
            var path = new TextField { value = browsing };
            path.AddToClassList("path");
            Entered(path, text =>
            {
                if (!Directory.Exists(text))
                    return false;
                Go(text);
                return true;
            });
            row.Add(path);
            var list = new ScrollView();
            list.AddToClassList("list");
            card.Add(list);
            foreach (var folder in Folders())
            {
                var fits = isScan ? StudioApp.IsScan(folder) : StudioApp.IsProject(folder);
                var name = System.IO.Path.GetFileName(folder.TrimEnd('/', '\\'));
                var entry = new Button(() => Go(folder)) { text = name == "" ? folder : name };
                entry.AddToClassList("folder");
                entry.EnableInClassList("fits", fits);
                list.Add(entry);
            }
            if (list.childCount == 0)
                list.Add(new Label(Texts.Get("studio.folder.empty")));
            Button(card, "scan.close", () => window = Window.None);

            void Go(string folder)
            {
                if (isScan && StudioApp.IsScan(folder))
                {
                    window = Window.None;
                    _ = app.New(folder);
                }
                else if (!isScan && StudioApp.IsProject(folder))
                {
                    window = Window.None;
                    app.Open(folder);
                }
                else
                    browsing = folder;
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

        // Pieces

        static VisualElement Add(VisualElement parent, string kind)
        {
            var element = new VisualElement { name = kind };
            element.AddToClassList(kind);
            parent.Add(element);
            return element;
        }

        VisualElement Card(string? title)
        {
            var card = Add(front, "card");
            if (title != null)
                card.Add(Heading(Texts.Get(title)));
            return card;
        }

        static Label Heading(string text)
        {
            var label = new Label(text);
            label.AddToClassList("heading");
            return label;
        }

        void Title(string text) => panel.Add(Heading(text));

        void Subtitle(string key)
        {
            var label = new Label(Texts.Get(key));
            label.AddToClassList("subheading");
            panel.Add(label);
        }

        static Button Button(VisualElement parent, string key, Action action)
        {
            var button = new Button(action) { name = key, text = Texts.Get(key) };
            parent.Add(button);
            return button;
        }

        void Buttons(params (string Key, Action Action)[] buttons)
        {
            var row = Add(panel, "row");
            foreach (var (key, action) in buttons)
                Button(row, key, action);
        }

        void Choice(VisualElement parent, string[] keys, int chosen, Action<int> choose)
        {
            var row = Add(parent, "choice");
            for (var i = 0; i < keys.Length; i++)
            {
                var index = i;
                Button(row, keys[i], () =>
                {
                    choose(index);
                    changed = true;
                }).EnableInClassList("chosen", i == chosen);
            }
        }

        static TextField Field(VisualElement parent, string key, string value)
        {
            var field = new TextField(Texts.Get(key)) { name = key, value = value };
            parent.Add(field);
            return field;
        }

        /// Takes the text on Enter and when the field is left. What cannot be read goes back to the last value.
        void Entered(TextField field, Func<string, bool> take)
        {
            field.isDelayed = true;
            field.selectAllOnFocus = true;
            field.RegisterValueChangedCallback(e =>
            {
                if (!take(e.newValue))
                    field.SetValueWithoutNotify(e.previousValue);
                changed = true;
            });
        }

        /// Shows the change while the slider moves and makes it one step when it is let go.
        void Slider(string key, float low, float high, float value, Func<float, string> show, Func<float, Func<Project, Edit?>> change)
        {
            var slider = new Slider(Texts.Get(key), low, high) { name = key, value = value };
            var number = new Label(show(value));
            number.AddToClassList("number");
            slider.Add(number);
            slider.RegisterCallback<PointerDownEvent>(_ => sliding = true, TrickleDown.TrickleDown);
            slider.RegisterCallback<PointerCaptureOutEvent>(_ => End());
            slider.RegisterCallback<PointerUpEvent>(_ => End());
            slider.RegisterValueChangedCallback(e =>
            {
                number.text = show(e.newValue);
                if (sliding)
                    app.Preview(change(e.newValue));
                else
                    app.Do(change(e.newValue));
            });
            panel.Add(slider);

            void End()
            {
                sliding = false;
                app.Commit();
            }
        }
    }
}
