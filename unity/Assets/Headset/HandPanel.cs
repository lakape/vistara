using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core.Sync;

namespace Vistara.Headset
{
    /// What the screen shows: the way to the Studio, or what can be changed. Built again when something has changed.
    public sealed class HandPanel : Forms
    {
        readonly HeadsetApp app;
        readonly VisualElement bar, foot, message;
        readonly Label speed;
        object? drawn;
        bool settings, measures;
        /// The address of the Studio while it is being typed.
        string? typing;
        float messageUntil, measuredFrom, longest;
        int frames;

        public HandPanel(HeadsetApp app, VisualElement root) : base(app, false)
        {
            this.app = app;
            bar = Add(root, "bar");
            root.Add(panel);
            foot = Add(root, "foot");
            speed = new Label();
            message = Add(root, "message");
            message.pickingMode = PickingMode.Ignore;
            message.style.display = DisplayStyle.None;
        }

        public void Say(string key)
        {
            message.Clear();
            message.Add(new Label(Texts.Get(key)));
            message.style.display = DisplayStyle.Flex;
            messageUntil = Time.unscaledTime + 6;
        }

        public bool HasMessage => messageUntil > 0;

        public void Update()
        {
            if (HasMessage && Time.unscaledTime > messageUntil)
            {
                message.style.display = DisplayStyle.None;
                messageUntil = 0;
            }
            Measure();
            var state = (app.IsOpen, app.Selected, app.Project, app.Body.Height, app.Storey, settings, app.Pairing?.State, app.Pairing?.Code, app.NeedsPairing, app.Link, app.Waiting, app.Problems, app.Tape.IsOn, app.PlacesNote, typing, app.Typed);
            if (IsUsed || (!changed && state.Equals(drawn)))
                return;
            (drawn, changed) = (state, false);
            var scroll = panel.scrollOffset;
            bar.Clear();
            panel.Clear();
            foot.Clear();
            if (typing != null && app.Pairing == null)
                DrawAddress(typing);
            else if (app.NeedsPairing)
                DrawPairing();
            else if (!app.IsOpen)
            {
                Title(Texts.Get("headset.looking"));
                panel.Add(new Label(Texts.Get("headset.looking.open")));
                AddAddress();
            }
            else
                DrawProject();
            foreach (var part in new[] { bar, foot })
                part.style.display = part.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            panel.scrollOffset = scroll;
        }

        void DrawProject()
        {
            Button(bar, "studio.undo", app.Undo);
            Button(bar, "studio.redo", app.Redo);
            Add(bar, "space");
            Button(bar, "measure.title", ToggleTape).EnableInClassList("main", app.Tape.IsOn);
            Button(bar, settings ? "settings.done" : "settings.title", () => settings = !settings);
            if (settings)
            {
                Title(Texts.Get("settings.title"));
                panel.Add(new Label(Texts.Get("headset.eye")));
                Choice(panel, new[] { "studio.eye.standing", "studio.eye.sitting", "studio.eye.child" }, (int)app.Body.Height, i => app.Body.Height = (EyeHeight)i);
                DrawSettings(panel);
                var show = new Toggle(Texts.Get("headset.speed")) { value = measures };
                show.RegisterValueChangedCallback(e => (measures, changed) = (e.newValue, true));
                panel.Add(show);
                Buttons(("headset.pair", app.Pair), ("headset.address", Type));
            }
            else
            {
                if (app.Selected == null && !app.Tape.IsOn && !app.PlacesNote)
                    DrawStoreys();
                DrawSelection("headset.help");
            }
            foot.Add(new Label(app.Link switch
            {
                LinkState.Connected => Texts.Get("headset.connected"),
                LinkState.NotPaired => Texts.Get("headset.removed"),
                LinkState.OtherVersion => Texts.Get("headset.other_version"),
                _ => Texts.Get("headset.alone", ("count", app.Waiting.ToString(Texts.Culture))),
            }));
            if (measures)
                foot.Add(speed);
        }

        void DrawPairing()
        {
            Title(Texts.Get("studio.connect"));
            var pairing = app.Pairing;
            if (pairing == null)
            {
                panel.Add(new Label(Texts.Get("headset.looking")));
                panel.Add(new Label(Texts.Get("headset.looking.pair")));
                AddAddress();
            }
            else
            {
                panel.Add(new Label(Texts.Get("studio.connect.compare")));
                var code = new Label(pairing.Code) { name = "code" };
                code.AddToClassList("code");
                panel.Add(code);
                if (pairing.State == PairingState.Comparing)
                {
                    Button(panel, "studio.connect.yes", () => pairing.Answer(true)).AddToClassList("main");
                    Button(panel, "studio.connect.no", () => pairing.Answer(false));
                }
                else
                    panel.Add(new Label(Texts.Get("headset.waiting")));
            }
            if (app.IsOpen)
                Button(panel, "scan.close", app.StopPairing);
        }

        void Type() => typing = app.Typed ?? "";

        void AddAddress()
        {
            if (app.Typed != null)
                panel.Add(new Label(Texts.Get("headset.looking.address", ("address", app.Typed))));
            Buttons(("headset.address", Type));
        }

        /// A number pad, as a headset has no keyboard.
        void DrawAddress(string address)
        {
            Title(Texts.Get("headset.address"));
            panel.Add(new Label(Texts.Get("headset.address.hint")));
            var shown = new Label(address == "" ? "…" : address) { name = "address" };
            shown.AddToClassList("address");
            panel.Add(shown);
            foreach (var line in new[] { "123", "456", "789", ".0:" })
            {
                var row = Add(panel, "keys");
                foreach (var key in line)
                    row.Add(new Button(() => typing = address.Length < 21 ? address + key : address) { name = "key" + key, text = key.ToString() });
            }
            Buttons(("headset.address.back", () => typing = address.Length > 0 ? address[..^1] : ""), ("scan.close", () => typing = null));
            var use = Button(panel, address == "" ? "headset.address.none" : "headset.address.use", () => (app.Typed, typing) = (address == "" ? null : address, null));
            use.AddToClassList("main");
            use.SetEnabled(address == "" ? app.Typed != null : IsAddress(address));
        }

        /// Four numbers, and a port if it is another one than usual.
        static bool IsAddress(string text)
        {
            try
            {
                var host = StudioLink.Split(text).Host.Split('.');
                return host.Length == 4 && host.All(n => byte.TryParse(n, out _));
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// Frames per second and the longest frame, once a second.
        void Measure()
        {
            if (!measures)
                return;
            frames++;
            longest = Mathf.Max(longest, Time.unscaledDeltaTime);
            var seconds = Time.unscaledTime - measuredFrom;
            if (seconds < 1)
                return;
            speed.text = Texts.Get("headset.speed.value", ("frames", (frames / seconds).ToString("0", Texts.Culture)), ("longest", (longest * 1000).ToString("0", Texts.Culture)));
            Debug.Log(FormattableString.Invariant($"Speed: {frames / seconds:0.0} frames per second, longest {longest * 1000:0.0} ms"));
            (frames, longest, measuredFrom) = (0, 0, Time.unscaledTime);
        }
    }
}
