using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;

namespace Vistara.Headset
{
    /// What the screen shows: the way to the Studio, or what can be changed. Built again when something has changed.
    public sealed class HandPanel : FollowerForms
    {
        readonly HeadsetApp app;
        readonly VisualElement bar, foot, message;
        object? drawn;
        bool settings;
        float messageUntil;

        public HandPanel(HeadsetApp app, VisualElement root) : base(app, false)
        {
            this.app = app;
            bar = Add(root, "bar");
            root.Add(panel);
            foot = Add(root, "foot");
            message = Add(root, "message");
            message.pickingMode = PickingMode.Ignore;
            message.style.display = DisplayStyle.None;
        }

        public override void Say(string key)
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
            var state = (app.IsOpen, app.Selected, app.Project, app.Body.Height, app.Storey, settings, app.Pairing?.State, app.Pairing?.Code, app.NeedsPairing, app.Link, app.Waiting, app.Problems, app.Tape.IsOn, app.Places, app.Missing.Kind, app.Preparing, Typing, app.Typed);
            if (IsUsed || (!changed && state.Equals(drawn)))
                return;
            (drawn, changed) = (state, false);
            var scroll = panel.scrollOffset;
            bar.Clear();
            panel.Clear();
            foot.Clear();
            if (!DrawWay())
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
                var show = new Toggle(Texts.Get("headset.speed")) { value = app.ShowsSpeed };
                show.RegisterValueChangedCallback(e => app.ShowsSpeed = e.newValue);
                panel.Add(show);
                Buttons(("headset.pair", app.Pair), ("headset.address", TypeAddress));
            }
            else
            {
                if (app.Selected == null && !app.Tape.IsOn && !app.Places)
                    DrawStoreys();
                DrawSelection("headset.help");
            }
            AddPreparing(foot);
            foot.Add(DrawLink());
        }
    }
}
