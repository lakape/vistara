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
using Vistara.Core.Sync;

namespace Vistara.Studio
{
    /// The bar, the panel on the right and what lies in front of them. It is built again when something has changed.
    public sealed class Interface : Forms
    {
        enum Window { None, Project, Scan, Model, Connect, Settings }

        readonly StudioApp app;
        readonly VisualElement root, bar, front, message;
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
            root.Add(panel);
            front = Add(root, "front");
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
            var state = (app.IsOpen, app.Selected, app.Project, app.Rig.Walks, app.Rig.Height, window, browsing, pairing?.State, pairing?.Code, app.Busy, app.Problems, app.Tape.IsOn);
            if (IsUsed || (!changed && state.Equals(drawn)))
            {
                if (app.Busy != null && front.Q<ProgressBar>() is { } progress)
                    progress.value = app.Progress * 100;
                return;
            }
            (drawn, changed) = (state, false);
            var scroll = panel.scrollOffset;
            DrawBar();
            DrawPanel();
            DrawFront(pairing);
            panel.scrollOffset = scroll;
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
            Button(bar, "measure.title", ToggleTape).EnableInClassList("main", app.Tape.IsOn);
            Add(bar, "space");
            Button(bar, "studio.connect", () =>
            {
                app.Server!.OpenPairing();
                window = Window.Connect;
            });
            Button(bar, "settings.title", () => window = Window.Settings);
        }

        // Panel

        protected override Action AddFurniture => () => Browse(Window.Model, Directory.Exists(models) ? models : Home);

        void DrawPanel()
        {
            panel.Clear();
            panel.style.display = app.IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
            if (!app.IsOpen)
                return;
            if (app.Rig.Walks && app.Selected == null && !app.Tape.IsOn)
            {
                Title(Texts.Get("headset.eye"));
                Choice(panel, new[] { "studio.eye.standing", "studio.eye.sitting", "studio.eye.child" }, (int)app.Rig.Height, i =>
                {
                    app.Rig.Height = (EyeHeight)i;
                    app.Rig.Place();
                });
                Add(panel, "gap");
            }
            DrawSelection(app.Rig.Walks ? "studio.help.walk" : "studio.help.overview");
        }

        // In front

        void DrawFront(Pairing? pairing)
        {
            front.Clear();
            if (app.Busy != null)
            {
                var card = Card(null);
                card.Add(new Label(Texts.Get(app.Busy)));
                if (app.Progress >= 0)
                    card.Add(new ProgressBar { value = app.Progress * 100 });
            }
            else if (window == Window.Settings)
            {
                var card = Card("settings.title");
                DrawSettings(card);
                Button(card, "settings.done", () => window = Window.None);
            }
            else if (window == Window.Connect && app.IsOpen)
                DrawConnect(pairing);
            else if (window == Window.Project || window == Window.Scan || (window == Window.Model && app.IsOpen))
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
            var (isScan, isModel) = (window == Window.Scan, window == Window.Model);
            var card = Card(isModel ? "furniture.add" : isScan ? "studio.import" : "studio.open");
            card.AddToClassList("folders");
            var row = Add(card, "row");
            Button(row, "studio.folder.up", () => browsing = Directory.GetParent(browsing)?.FullName ?? "");
            var path = new TextField { value = browsing };
            path.AddToClassList("path");
            Entered(path, text =>
            {
                if (!Directory.Exists(text) && !(isModel && File.Exists(text)))
                    return false;
                Go(text);
                return true;
            });
            row.Add(path);
            var list = new ScrollView();
            list.AddToClassList("list");
            card.Add(list);
            foreach (var folder in isModel ? Folders().Concat(Models()) : Folders())
            {
                var fits = isModel ? File.Exists(folder) : isScan ? StudioApp.IsScan(folder) : StudioApp.IsProject(folder);
                var name = System.IO.Path.GetFileName(folder.TrimEnd('/', '\\'));
                var entry = new Button(() => Go(folder)) { text = name == "" ? folder : name };
                entry.AddToClassList("folder");
                entry.EnableInClassList("fits", fits);
                list.Add(entry);
            }
            if (list.childCount == 0)
                list.Add(new Label(Texts.Get(isModel ? "furniture.add.empty" : "studio.folder.empty")));
            Button(card, "scan.close", () => window = Window.None);

            void Go(string folder)
            {
                if (isModel && File.Exists(folder))
                {
                    window = Window.None;
                    models = Path.GetDirectoryName(folder)!;
                    _ = app.Add(folder);
                }
                else if (isScan && StudioApp.IsScan(folder))
                {
                    window = Window.None;
                    _ = app.New(folder);
                }
                else if (!isScan && !isModel && StudioApp.IsProject(folder))
                {
                    window = Window.None;
                    app.Open(folder);
                }
                else
                    browsing = folder;
            }

            IEnumerable<string> Models()
            {
                try
                {
                    return browsing == "" ? Array.Empty<string>() : Directory.GetFiles(browsing).Where(f => f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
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
