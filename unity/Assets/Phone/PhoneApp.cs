using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.Phone
{
    /// The app on an Android phone: follows the Studio like a headset, and takes what other apps share.
    public sealed class PhoneApp : Follower
    {
        PhonePanel ui = null!;
        Marker marker = null!;
        /// The highest storey that is shown from outside.
        double top = double.MaxValue;
        float lookAgain;

        public Rig Rig { get; private set; } = null!;
        public PhonePanel Panel => ui;
        protected override DeviceKind Kind => DeviceKind.Phone;
        protected override Room? RoomInView() => Rig.RoomInView();
        protected override void Say(string key) => ui.Say(key);
        protected override void LookAt(Vector3 place) => Rig.LookAt(place);
        protected override void Scaled(float by) => Rig.Scale(by);
        protected override void Opened() => Rig.Frame(Project);

        public override int Storey
        {
            get => Storeys.At(Levels, Rig.Walks ? Rig.Spot.y : top);
            set
            {
                if (value == Storey)
                    return;
                if (!Rig.Walks)
                {
                    top = value == Levels.Count - 1 ? double.MaxValue : Levels[value];
                    Highest = value == Levels.Count - 1 ? (int?)null : value;
                }
                else if (RoomOn(value, Rig.Spot) is { } room)
                    Rig.StandIn(room);
            }
        }

        public void Walk(bool on)
        {
            if (on == Rig.Walks)
                return;
            Select(null);
            var storey = Storey;
            Highest = null;
            Rig.Walk(on);
            if (Rig.Walks)
                return;
            Rig.Frame(Project);
            top = storey == Levels.Count - 1 ? double.MaxValue : Levels[storey];
            Highest = storey == Levels.Count - 1 ? (int?)null : storey;
        }

        void Awake()
        {
            Begin("phone");
            Application.targetFrameRate = 60;
            QualitySettings.SetQualityLevel(Array.IndexOf(QualitySettings.names, "Phone"));
            Rig = Rig.Create(this);
            var document = gameObject.AddComponent<UIDocument>();
            var settings = Instantiate(panel);
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            // The unit of the style sheet is that of Android.
            settings.scale = Application.isMobilePlatform ? Mathf.Max(1, UnityEngine.Screen.dpi / 160) : 1;
            document.panelSettings = settings;
            document.rootVisualElement.styleSheets.Add(style);
            ui = new PhonePanel(this, document.rootVisualElement);
            marker = new Marker(this, assets);
            gameObject.AddComponent<Fingers>().Begin(this, ui, settings.scale);
            Inbox.Begin(Home ?? Private("phone"));
        }

        void Update()
        {
            Follow();
            if (IsOpen && Busy == null && !ui.IsAsking && Time.unscaledTime > lookAgain)
            {
                lookAgain = Time.unscaledTime + 0.5f;
                if (Inbox.Take() is { } next)
                    Take(next.File, next.Purpose);
            }
            // The button to go back.
            if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
                Back();
            if (ui.Stick != Vector2.zero && Rig.Walks)
                Rig.Step(ui.Stick, false, Time.deltaTime);
            ui.Update();
            marker.Update();
        }

        void LateUpdate() => DrawSigns(Rig.Camera);

        void Take(string file, string purpose)
        {
            var type = Path.GetExtension(file);
            if (type == ".glb")
                _ = Add(file);
            else if (type != ".jpg" && type != ".png")
                Say("phone.share.unknown");
            else if (purpose == Inbox.Cover && SelectedRoom != null)
                CoverWith(file);
            else
                ui.Ask(file);
        }

        void Back()
        {
            if (ui.Close())
                return;
            if (HasPreview)
                Cancel();
            else if (Tape.IsOn || PlacesNote)
                Measure(false);
            else if (Selected != null)
                Select(null);
            else if (Rig.Walks)
                Walk(false);
            else
                Inbox.Leave();
        }
    }
}
