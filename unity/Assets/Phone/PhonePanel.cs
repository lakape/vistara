using System;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Phone
{
    /// A bar at the top and a drawer at the bottom, or on the right if the phone lies on its side. Built again when something has changed.
    public sealed class PhonePanel : FollowerForms
    {
        const float StickSize = 120;

        readonly PhoneApp app;
        readonly VisualElement root, bar, drawer, head, foot, stick, knob, front, message;
        readonly Axes axes;
        readonly PrintCard printCard = new PrintCard();
        object? drawn;
        Selection? last;
        bool settings, isOpen, asks, sends, prints;
        float messageUntil;
        /// The part of the screen under the keyboard, and what was written in last.
        int covered;
        TextField? written;

        public PhonePanel(PhoneApp app, VisualElement root) : base(app, true)
        {
            (this.app, this.root) = (app, root);
            root.AddToClassList("root");
            root.AddToClassList("phone");
            root.pickingMode = PickingMode.Ignore;
            bar = Add(root, "bar");
            root.Add(axes = new Axes(() => app.Rig.Camera.transform.rotation, app.Rig.LookFrom, app.Rig.Turn));
            stick = Add(root, "stick");
            knob = Add(stick, "knob");
            knob.pickingMode = PickingMode.Ignore;
            Hold(bar);
            drawer = Add(root, "drawer");
            head = Add(drawer, "head");
            drawer.Add(panel);
            foot = Add(drawer, "foot");
            front = Add(root, "front");
            front.AddToClassList("open");
            Hold(front);
            message = Add(root, "message");
            message.pickingMode = PickingMode.Ignore;
            message.style.display = DisplayStyle.None;
            stick.RegisterCallback<PointerDownEvent>(e =>
            {
                stick.CapturePointer(e.pointerId);
                Push(e.localPosition);
            });
            stick.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (stick.HasPointerCapture(e.pointerId))
                    Push(e.localPosition);
            });
            stick.RegisterCallback<PointerUpEvent>(e => stick.ReleasePointer(e.pointerId));
            stick.RegisterCallback<PointerCaptureOutEvent>(_ => Push(Vector2.one * (StickSize / 2)));
        }

        /// To walk: x to the right, y forwards, at most 1.
        public Vector2 Stick { get; private set; }

        void Push(Vector2 at)
        {
            var way = Vector2.ClampMagnitude((at - Vector2.one * (StickSize / 2)) / (StickSize / 2 - 20), 1);
            Stick = new Vector2(way.x, -way.y);
            knob.style.translate = new Translate(way.x * (StickSize / 2 - 30), way.y * (StickSize / 2 - 30));
        }

        /// A finger there is on a button or a panel.
        public bool Covers(Vector2 screen)
        {
            if (root.panel == null)
                return false;
            var hit = root.panel.Pick(RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y)));
            return hit != null && hit != root;
        }

        public override void Say(string key)
        {
            message.Clear();
            message.Add(new Label(Texts.Get(key)));
            message.style.display = DisplayStyle.Flex;
            messageUntil = Time.unscaledTime + 6;
        }

        /// The size of a piece is asked for, so nothing else can come.
        public bool IsAsking => asks;

        public void Ask(string file, string? name = null, double?[]? size = null) => asks = BeginPiece(file, name, size);

        /// Closes what lies in front. False if nothing does.
        public bool Close()
        {
            var closes = asks || settings || sends || prints;
            (asks, settings, sends, prints, changed) = (false, false, false, false, true);
            return closes;
        }

        protected override Action AddPicture => () => Inbox.Choose(Inbox.Cover);

        public void Update()
        {
            if (messageUntil > 0 && Time.unscaledTime > messageUntil)
            {
                message.style.display = DisplayStyle.None;
                messageUntil = 0;
            }
            if (app.Selected != last)
                (last, isOpen, settings) = (app.Selected, app.Selected != null, false);
            var writing = Writing(root);
            var covers = writing != null ? Inbox.UnderKeyboard() : 0;
            var isHidden = writing != null && (covers != covered || writing != written);
            (covered, written) = (covers, writing);
            Arrange();
            Show(axes, app.IsOpen && app.ShowsAxes && !drawer.ClassListContains("whole"));
            axes.Update();
            if (isHidden)
                Reveal(writing!);
            var state = (app.IsOpen, app.Selected, app.Project, app.Rig.Walks, app.Rig.Height, app.Storey, (settings, isOpen, asks, sends, prints, printCard.Revision), app.Shipping is { } way ? (way.Count, (int)(way.Done * 100)) : (0, 0), app.Busy, app.Pairing?.State, app.Pairing?.Code, app.NeedsPairing, app.Link, app.Waiting, app.Problems, app.Tape.IsOn, app.Places, app.Missing.Kind, app.Preparing, app.Tape.IsDone ? app.Tape.Metres : null, Typing, app.Typed);
            if (IsUsed || (!changed && state.Equals(drawn)))
                return;
            (drawn, changed) = (state, false);
            var (scroll, field) = (panel.scrollOffset, writing?.name);
            foreach (var part in new[] { bar, head, panel, foot, front })
                part.Clear();
            if (Inbox.IsPart)
                Button(bar, "scans.title", Inbox.Leave);
            var finds = DrawWay();
            if (!finds)
                DrawProject();
            var shows = finds || settings || isOpen || app.Tape.IsOn || app.Places;
            drawer.EnableInClassList("whole", finds || settings);
            Show(bar, !finds || Inbox.IsPart);
            Show(head, !finds);
            Show(panel, shows);
            Show(foot, foot.childCount > 0);
            Show(stick, !finds && app.Rig.Walks && !settings);
            Show(front, asks || sends || prints || app.Busy != null);
            if (asks || sends || prints || app.Busy != null)
                DrawFront();
            panel.scrollOffset = scroll;
            WriteOn(root, field);
        }

        /// Once everything has moved above the keyboard.
        static void Reveal(TextField field) => field.schedule.Execute(() =>
        {
            for (var part = field.parent; part != null; part = part.parent)
                if (part is ScrollView list)
                    list.ScrollTo(field);
        }).StartingIn(100);

        static void Show(VisualElement part, bool on) => part.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;

        void DrawProject()
        {
            Choice(bar, new[] { "studio.view.overview", "studio.view.walk" }, app.Rig.Walks ? 1 : 0, i => app.Walk(i == 1));
            Add(bar, "space");
            if (app.Shipping is { } way)
            {
                foot.Add(new Label(Texts.Get("phone.photos.sending", ("count", way.Count.ToString(Texts.Culture)))));
                foot.Add(new ProgressBar { value = (float)way.Done * 100 });
            }
            AddPreparing(foot);
            Button(bar, settings ? "settings.done" : "settings.title", () => settings = !settings);
            Button(head, "studio.undo", app.Undo);
            Button(head, "studio.redo", app.Redo);
            Add(head, "space");
            if (settings)
            {
                DrawSettings(panel);
                if (!Inbox.IsPart)
                    Buttons(("headset.pair", app.Pair), ("headset.address", TypeAddress));
                foot.Add(DrawLink());
                return;
            }
            if (app.Tape.IsOn || app.Places || isOpen)
            {
                if (isOpen)
                    Button(head, "phone.hide", () =>
                    {
                        isOpen = false;
                        app.Select(null);
                    });
                if (app.Selected == null && !app.Tape.IsOn && !app.Places)
                {
                    DrawStoreys();
                    if (app.Rig.Walks)
                    {
                        panel.Add(new Label(Texts.Get("headset.eye")));
                        Choice(panel, new[] { "studio.eye.standing", "studio.eye.sitting", "studio.eye.child" }, (int)app.Rig.Height, i =>
                        {
                            app.Rig.Height = (EyeHeight)i;
                            app.Rig.Place();
                        });
                    }
                    Button(panel, "furniture.add", () => Inbox.Choose(Inbox.Piece)).AddToClassList("main");
                    if (Inbox.IsPart)
                        Button(panel, "measure.title", ToggleTape);
                    else
                        Buttons(("measure.title", ToggleTape), ("photos.start", () => sends = true));
                    if (app.Project.Rooms.Count > 0 || app.Project.Furniture.Count > 0)
                        Button(panel, "print.title", () =>
                        {
                            printCard.Open(app);
                            prints = true;
                        });
                }
                else if (app.SelectedFurniture != null)
                    Button(panel, "print.title", () =>
                    {
                        printCard.Open(app);
                        prints = true;
                    });
                DrawSelection(app.Rig.Walks ? "phone.help.walk" : "phone.help.overview");
            }
            else
                Button(head, "phone.show", () => isOpen = true).AddToClassList("main");
        }

        void DrawFront()
        {
            var card = new ScrollView { name = "card" };
            card.AddToClassList("card");
            front.Add(card);
            if (app.Busy != null)
                card.Add(new Label(Texts.Get(app.Busy)));
            else if (prints)
            {
                card.Add(Heading(Texts.Get("print.title")));
                printCard.Draw(card.contentContainer, app, "print.share", (build, options, fileName) =>
                {
                    try
                    {
                        var path = Path.Combine(Application.temporaryCachePath, "export", fileName);
                        build.Save(path, options.Format);
                        prints = false;
                        if (!Inbox.Share(path, PrintModel.MimeType(options.Format)))
                            Say("print.failed");
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
                    {
                        prints = false;
                        Say("print.failed");
                    }
                }, () => prints = false);
            }
            else if (sends)
            {
                card.Add(Heading(Texts.Get("photos.start")));
                card.Add(new Label(Texts.Get("phone.photos.hint")));
                Button(card, "phone.photos.camera", () =>
                {
                    if (!Inbox.OpenCamera())
                        Say("phone.photos.no_camera");
                });
                Button(card, "phone.photos.choose", () =>
                {
                    sends = false;
                    Inbox.Choose(Inbox.Photos);
                }).AddToClassList("main");
                Button(card, "scan.close", () => sends = false);
            }
            else
            {
                card.Add(Heading(Texts.Get("furniture.add")));
                DrawPiece(card.contentContainer, () => asks = false);
            }
        }

        /// The rooms are drawn beside the panels, and nothing lies below the camera of the phone.
        void Arrange()
        {
            var all = root.layout;
            if (!(all.width > 0 && all.height > 0))
                return;
            var unit = all.width / Screen.width;
            var safe = Screen.safeArea;
            var (left, right, up, down) = (safe.xMin * unit, (Screen.width - safe.xMax) * unit, (Screen.height - safe.yMax) * unit, safe.yMin * unit);
            down = Mathf.Max(down, covered * unit);
            var isWide = all.width > all.height;
            root.EnableInClassList("wide", isWide);
            (bar.style.paddingTop, bar.style.height, bar.style.paddingLeft, bar.style.paddingRight) = (up, 56 + up, 8 + left, 8 + right);
            (drawer.style.paddingBottom, drawer.style.paddingRight, drawer.style.paddingLeft) = (down, right, isWide ? 0 : left);
            var isWhole = drawer.ClassListContains("whole");
            drawer.style.top = isWhole ? (bar.resolvedStyle.display == DisplayStyle.None ? up : 56 + up) : isWide ? 56 + up : StyleKeyword.Auto;
            drawer.style.maxHeight = isWhole || isWide ? StyleKeyword.None : new StyleLength(covered > 0 ? down + (all.height - down - bar.layout.height) * 0.7f : all.height * 0.48f);
            (front.style.paddingTop, front.style.paddingBottom) = (up, down);
            // Lying on its side, a drawer with nothing in it leaves the height to the rooms.
            var isShut = isWide && !isWhole && panel.style.display == DisplayStyle.None;
            drawer.style.bottom = isShut ? StyleKeyword.Auto : 0;
            if (isWhole)
                return;
            var (beside, below, above) = (isWide && !isShut ? drawer.layout.width : 0, isWide ? 0 : drawer.layout.height, bar.layout.height);
            (stick.style.left, stick.style.bottom) = (20 + left, below + 20 + (isWide ? down : 0));
            message.style.bottom = below + 16 + (isWide ? down : 0);
            message.style.right = beside;
            (axes.style.top, axes.style.right) = (above + 8 + (isShut ? drawer.layout.height : 0), beside + 8 + (beside > 0 ? 0 : right));
            if (all.width > beside && all.height > below + above)
                app.Rig.Camera.rect = new Rect(0, below / all.height, 1 - beside / all.width, 1 - (below + above) / all.height);
        }
    }
}
