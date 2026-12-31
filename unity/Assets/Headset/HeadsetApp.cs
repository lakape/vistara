using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.XR;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.Headset
{
    /// The app on a headset: follows the Studio, keeps a copy of the project and works without the Studio too.
    public sealed class HeadsetApp : Follower
    {
        Screen screen = null!;
        HandPanel ui = null!;
        Marker marker = null!;
        AxesInHand axes = null!;
        FrameRate speed = null!;
        Pointer left = null!, right = null!;
        bool lowerLeft, lowerRight, upperLeft, upperRight, isShown, isAtRight, floorIsSet;

        public Body Body { get; private set; } = null!;
        public Screen Screen => screen;
        protected override DeviceKind Kind => DeviceKind.Headset;
        protected override Room? RoomInView() => Body.Room ?? Project.Rooms.FirstOrDefault();

        /// Goes there at once, also without stairs.
        public override int Storey
        {
            get => Storeys.At(Levels, Body.Standing.y);
            set
            {
                if (value != Storey && RoomOn(value, Body.Standing) is { } room)
                    Body.StandAt(RoomMesh.FreeSpot(room));
            }
        }
        protected override void Say(string key) => ui.Say(key);

        /// Whether the home is too heavy for this headset.
        public bool ShowsSpeed
        {
            get => PlayerPrefs.GetInt("speed", 0) != 0;
            set => PlayerPrefs.SetInt("speed", value ? 1 : 0);
        }

        void Awake()
        {
            Begin("headset");
            Body = Body.Create(this);
            screen = Screen.Create(panel, style, assets);
            ui = new HandPanel(this, screen.Root);
            marker = new Marker(this, assets);
            axes = new AxesInHand(assets);
            speed = new FrameRate(Body.Eye, assets);
            (left, right) = (new Pointer(this, Body, Body.Left, assets), new Pointer(this, Body, Body.Right, assets));
            isShown = true;
        }

        protected override void Opened()
        {
            var room = Project.Rooms.OrderByDescending(r => (r.Floor.Max(c => c.X) - r.Floor.Min(c => c.X)) * (r.Floor.Max(c => c.Y) - r.Floor.Min(c => c.Y))).FirstOrDefault();
            if (room != null)
                Body.StandAt(RoomMesh.FreeSpot(room));
            isShown = false;
        }

        void Update()
        {
            MeasureFromFloor();
            Follow();

            var now = Controls.Read();
            Press(now);
            var atLeft = isShown && !isAtRight ? null : isShown ? screen : null;
            var atRight = isShown && isAtRight ? null : isShown ? screen : null;
            // Without a project the screen stands in front of the user and both hands can use it.
            if (!IsOpen || NeedsPairing)
                (atLeft, atRight) = (null, screen);
            left.Update(now.Left, atLeft, false, right.Carries, Time.deltaTime);
            right.Update(now.Right, atRight, true, left.Carries, Time.deltaTime);
            var usesScreen = atRight != null && screen.Hit(right.Ray, out _, out _);
            Body.Move(now, !left.Carries, !right.Carries && !right.Aims && !usesScreen, Time.deltaTime);
            Hang(now);
            ui.Update();
            // At the upper right corner of the screen, or over the left hand while there is none.
            var corner = screen.transform;
            axes.Show(IsOpen && !NeedsPairing && ShowsAxes, isShown ? corner.position + corner.right * (Screen.Width / 2 + 0.06f) + corner.up * (Screen.Height / 2 - 0.05f) : Body.Left.position + Vector3.up * 0.1f, Body.Eye);
            marker.Update();
            Draw();
            DrawSigns(Body.Eye);
            speed.Update(Body.Eye, ShowsSpeed);
        }

        void Press(Controls now)
        {
            var (showLeft, showRight, undo) = (now.Left.Lower && !lowerLeft, now.Right.Lower && !lowerRight, (now.Left.Upper && !upperLeft) || (now.Right.Upper && !upperRight));
            (lowerLeft, lowerRight, upperLeft, upperRight) = (now.Left.Lower, now.Right.Lower, now.Left.Upper, now.Right.Upper);
            if (showLeft || showRight)
            {
                isShown = !isShown || isAtRight != showRight;
                isAtRight = showRight;
            }
            if (undo && IsOpen)
                Undo();
        }

        /// The screen floats over the hand that called it and faces the eyes.
        void Hang(Controls now)
        {
            var stands = !IsOpen || NeedsPairing;
            screen.gameObject.GetComponent<MeshRenderer>().enabled = stands || isShown || ui.HasMessage;
            var eye = Body.Eye.transform;
            if (stands || (!isShown && ui.HasMessage))
            {
                var ahead = Quaternion.Euler(0, eye.eulerAngles.y, 0) * Vector3.forward;
                var place = eye.position + ahead * 0.8f + Vector3.down * 0.15f;
                // Stays where it is until the user has turned away from it.
                if (Vector3.Distance(screen.transform.position, place) > 0.6f)
                    screen.transform.position = place;
            }
            else if (isShown)
                screen.transform.position = (isAtRight ? Body.Right : Body.Left).position + Vector3.up * (Screen.Height / 2 + 0.06f);
            else
                return;
            screen.transform.rotation = Quaternion.LookRotation(screen.transform.position - eye.position, Vector3.up);
        }

        /// The headset can start a moment after the app.
        void MeasureFromFloor()
        {
            if (floorIsSet)
                return;
            var inputs = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(inputs);
            floorIsSet = inputs.Count > 0 && inputs.All(i => i.running && i.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor));
        }
    }
}
