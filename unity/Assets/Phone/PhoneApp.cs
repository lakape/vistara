using System;
using System.Collections.Generic;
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
    /// The app on an Android phone, and the part of the iPhone app that shows a project: follows the Studio like a headset, and takes what other apps share.
    public sealed class PhoneApp : Follower
    {
        PhonePanel ui = null!;
        Marker marker = null!;
        /// The highest storey that is shown from outside.
        double top = double.MaxValue;
        float lookAgain;
        /// Photos on their way to the Studio, each lot in a folder that is called like its scan.
        string outbox = "";
        readonly Dictionary<string, int> shipped = new Dictionary<string, int>();

        public Rig Rig { get; private set; } = null!;
        public PhonePanel Panel => ui;
        protected override DeviceKind Kind => DeviceKind.Phone;
        protected override Room? RoomInView() => Rig.RoomInView();
        public override bool IsInside => Rig.Walks;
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
            // On an iPhone Unity shows errors over the buttons, also in a finished app.
            Debug.developerConsoleEnabled = Debug.isDebugBuild;
            Application.targetFrameRate = 60;
            QualitySettings.SetQualityLevel(Array.IndexOf(QualitySettings.names, "Phone"));
            FromWebP = Inbox.FromWebP;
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
            var home = Home ?? Private("phone");
            Inbox.Begin(home);
            outbox = Path.Combine(home, "outbox");
            if (Directory.Exists(outbox))
                foreach (var lot in Directory.GetDirectories(outbox))
                    Ship(lot);
        }

        void Update()
        {
            Follow();
            if (IsOpen && Busy == null && !ui.IsAsking && Time.unscaledTime > lookAgain)
            {
                lookAgain = Time.unscaledTime + 0.5f;
                if (Inbox.TakePhotos() is { } photos)
                    Pack(photos);
                if (Inbox.Take() is { } next)
                    Take(next.File, next.Purpose);
            }
            // The button to go back.
            if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
                Back();
            if (ui.Stick != Vector2.zero && Rig.Walks)
                Rig.Step(ui.Stick, false, Time.deltaTime);
            // A phone that sleeps sends nothing.
            UnityEngine.Screen.sleepTimeout = shipped.Count > 0 && Link == LinkState.Connected ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
            ui.Update();
            marker.Update();
        }

        void LateUpdate() => DrawSigns(Rig.Camera);

        void Take(string file, string purpose)
        {
            var type = Path.GetExtension(file);
            if (type == ".glb")
                _ = Add(file);
            else if (type == ".link")
                Fetch(File.ReadAllText(file));
            else if (type != ".jpg" && type != ".png")
                Say("phone.share.unknown");
            else if (purpose == Inbox.Cover && SelectedRoom != null)
                CoverWith(file);
            else
                ui.Ask(file);
        }

        async void Fetch(string shared)
        {
            if (!(WebLink.Find(shared) is { } link))
                Say("phone.share.unknown");
            else if (await FromLink(link) is not { } found)
                return;
            else if (found.IsModel)
                await Add(found.File, found.Name);
            else
                ui.Ask(found.File, found.Name, found.Size);
        }

        // Photos for the Studio

        /// How many photos are on their way, and how much of them is there, from 0 to 1. Null if there are none.
        public (int Count, double Done)? Shipping =>
            shipped.Count == 0 ? ((int, double)?)null : (shipped.Values.Sum(), shipped.Average(s => Sent(s.Key) ?? 0));

        void Pack(string photos)
        {
            foreach (var file in Directory.GetFiles(photos).Where(f => !f.EndsWith(".jpg")))
                File.Delete(file);
            if (Directory.GetFiles(photos).Length == 0)
            {
                Directory.Delete(photos);
                Say("phone.photos.unknown");
                return;
            }
            var lot = Path.Combine(outbox, Part.NewId());
            Directory.CreateDirectory(lot);
            Directory.Move(photos, Path.Combine(lot, "photos"));
            Ship(lot);
        }

        async void Ship(string lot)
        {
            var id = Path.GetFileName(lot);
            try
            {
                shipped[id] = Directory.GetFiles(Path.Combine(lot, "photos")).Length;
                if (!File.Exists(Path.Combine(lot, "scan.json")))
                    ProjectFolder.WritePhotos(lot, id);
                await Send(lot);
            }
            catch (Exception e) when (e is IOException || e is FormatException)
            {
                // The app was stopped before all of it was there.
                Arrived(id, false);
            }
        }

        /// The photos are still where the user has taken them.
        protected override void Arrived(string id, bool isTaken)
        {
            if (!shipped.Remove(id))
                return;
            Directory.Delete(Path.Combine(outbox, id), true);
            Say(isTaken ? "phone.photos.arrived" : "phone.photos.refused");
        }

        void Back()
        {
            if (ui.Close())
                return;
            if (HasPreview)
                Cancel();
            else if (Tape.IsOn || Places)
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
