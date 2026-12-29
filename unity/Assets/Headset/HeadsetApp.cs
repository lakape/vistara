using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.XR;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.Headset
{
    /// The app on a headset: follows the Studio, keeps a copy of the project and works without the Studio too.
    public sealed class HeadsetApp : Workbench
    {
        Identity identity = null!;
        string typedFile = null!;
        StudioLink? link;
        Screen screen = null!;
        HandPanel ui = null!;
        Marker marker = null!;
        Pointer left = null!, right = null!;
        bool lowerLeft, lowerRight, upperLeft, upperRight, isShown, isAtRight, wantsPairing, floorIsSet;
        Task<Pairing?>? search;
        float searchAgain;

        public Body Body { get; private set; } = null!;
        public Screen Screen => screen;
        public Pairing? Pairing { get; private set; }
        public LinkState Link => link?.State ?? LinkState.Searching;
        /// Changes the Studio has not got yet.
        public int Waiting => link?.Waiting ?? 0;
        public bool NeedsPairing => wantsPairing || identity.Paired.Count == 0;

        protected override SharedProject? Shared => link?.Shared;
        protected override ProjectFolder? Folder => link?.Folder;
        protected override Room? RoomInView() => Body.Room ?? Project.Rooms.FirstOrDefault();

        /// Goes there at once, as nobody can walk up stairs in VR.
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

        /// For tests: another folder than the one of the user, and the address of a Studio, or null to search the network.
        public static string? Home { get; set; }
        public static string? Address { get; set; }

        void Awake()
        {
            Begin();
            var home = Home ?? Private();
            identity = Identity.Open(Path.Combine(home, "identity"));
            link = new StudioLink(Path.Combine(home, "projects"), identity, Address);
            typedFile = Path.Combine(home, "studio.txt");
            try
            {
                if (File.Exists(typedFile))
                    link.Typed = File.ReadAllText(typedFile);
            }
            catch (Exception e) when (e is IOException || e is FormatException)
            {
                // Then it has to be typed again.
            }
            Body = Body.Create(this);
            screen = Screen.Create(panel, style, assets);
            ui = new HandPanel(this, screen.Root);
            marker = new Marker(this, assets);
            (left, right) = (new Pointer(this, Body, Body.Left, assets), new Pointer(this, Body, Body.Right, assets));
            isShown = true;
        }

        /// Where no other app can read the key and the rooms.
        static string Private()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var folder = activity.Call<AndroidJavaObject>("getFilesDir");
            return folder.Call<string>("getAbsolutePath");
#else
            return Path.Combine(Application.persistentDataPath, "headset");
#endif
        }

        void OnDestroy()
        {
            Pairing?.Dispose();
            link?.Dispose();
        }

        /// Headsets stop an app without closing it. What is saved by then is there the next time.
        void OnApplicationPause(bool paused)
        {
            if (paused)
                Commit();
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
            while (link!.Notices.TryTake(out var notice))
                Tell(notice);
            Connect();
            Draw();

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
            marker.Update();
            Draw();
            DrawSigns(Body.Eye);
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

        // The Studio

        /// Where the Studio is, for networks where it cannot be found. Null to only search.
        public string? Typed
        {
            get => link?.Typed;
            set
            {
                link!.Typed = value;
                searchAgain = 0;
                if (value != null)
                    File.WriteAllText(typedFile, value);
                else
                    File.Delete(typedFile);
            }
        }

        public void Pair() => wantsPairing = true;

        public void StopPairing()
        {
            wantsPairing = false;
            Pairing?.Answer(false);
        }

        /// Looks for a Studio where the user has opened pairing, until one is found.
        void Connect()
        {
            if (Pairing != null)
            {
                if (Pairing.State == PairingState.Paired)
                    wantsPairing = false;
                else if (Pairing.State == PairingState.Failed)
                    Say("studio.connect.failed");
                else
                    return;
                Pairing.Dispose();
                Pairing = null;
                searchAgain = Time.unscaledTime + 3;
            }
            if (search is { IsCompleted: true })
            {
                Pairing = search.Status == TaskStatus.RanToCompletion ? search.Result : null;
                (search, searchAgain) = (null, Time.unscaledTime + 1);
                if (Pairing != null && !NeedsPairing)
                {
                    Pairing.Dispose();
                    Pairing = null;
                }
            }
            else if (search == null && NeedsPairing && Pairing == null && Time.unscaledTime > searchAgain)
            {
                var (me, address, typed) = (identity, Address, Typed);
                search = Task.Run(() => Search(me, address, typed));
            }
        }

        static Pairing? Search(Identity me, string? address, string? typed)
        {
            // Only looked for if nobody waits at the address.
            IEnumerable<(string Host, int Port)> Studios()
            {
                if ((address ?? typed) is { } known)
                    yield return StudioLink.Split(known);
                if (address == null)
                    foreach (var found in Discovery.Find())
                        yield return (found.Address.ToString(), found.Port);
            }
            foreach (var (host, port) in Studios())
                try
                {
                    return Core.Sync.Pairing.Connect(host, port, me, DeviceKind.Headset);
                }
                catch (IOException)
                {
                    // Pairing is not open there.
                }
            return null;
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
