using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using Vistara.Core;
using Vistara.Core.Sync;

namespace Vistara.App
{
    /// An app that follows the Studio, keeps a copy of the project and works without the Studio too.
    public abstract class Follower : Workbench
    {
        Identity identity = null!;
        string typedFile = null!;
        StudioLink? link;
        bool wantsPairing;
        Task<Pairing?>? search;
        float searchAgain, readAgain;

        protected abstract DeviceKind Kind { get; }
        public Pairing? Pairing { get; private set; }
        public LinkState Link => link?.State ?? LinkState.Searching;
        /// Changes the Studio has not got yet.
        public int Waiting => link?.Waiting ?? 0;
        public bool NeedsPairing => wantsPairing || identity.Paired.Count == 0;

        protected override SharedProject? Shared => link?.Shared;
        protected override ProjectFolder? Folder => link?.Folder;

        /// For tests: another folder than the one of the user, and the address of a Studio, or null to search the network.
        public static string? Home { get; set; }
        public static string? Address { get; set; }

        /// Name is that of the folder in the editor.
        protected void Begin(string name)
        {
            Begin();
            var home = Home ?? Private(name);
            identity = Identity.Open(Path.Combine(home, "identity"));
            link = new StudioLink(Path.Combine(home, "projects"), identity, Address);
            typedFile = Path.Combine(home, "studio.txt");
            ReadTyped();
        }

        void ReadTyped()
        {
            try
            {
                if (File.Exists(typedFile))
                    link!.Typed = File.ReadAllText(typedFile);
            }
            catch (Exception e) when (e is IOException || e is FormatException)
            {
                // Then it has to be typed again.
            }
        }

        /// Where no other app can read the key and the rooms.
        protected static string Private(string name)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var folder = activity.Call<AndroidJavaObject>("getFilesDir");
            return folder.Call<string>("getAbsolutePath");
#elif UNITY_IOS && !UNITY_EDITOR
            return VistaraHome();
#else
            return Path.Combine(Application.persistentDataPath, name);
#endif
        }

#if UNITY_IOS && !UNITY_EDITOR
        /// The other folder of iOS is the one that the Files app shows.
        [System.Runtime.InteropServices.DllImport("__Internal")]
        static extern string VistaraHome();
#endif

        void OnDestroy()
        {
            Pairing?.Dispose();
            link?.Dispose();
        }

        /// Phones and headsets stop an app without closing it. What is saved by then is there the next time.
        void OnApplicationPause(bool paused)
        {
            if (paused)
                Commit();
        }

        /// Goes to the Studio as soon as there is one, and goes on after interruptions.
        protected Task Send(string scan) => Task.Run(() => link!.SendScan(scan));

        /// From 0 to 1. Null if it is not on its way.
        protected double? Sent(string id) => link!.ScanProgress(id);

        /// The Studio has checked a scan. If it does not take it, it never will.
        protected virtual void Arrived(string id, bool isTaken) { }

        /// Once for each picture.
        protected void Follow()
        {
            while (link!.Notices.TryTake(out var notice))
                if (notice.Kind == NoticeKind.ScanArrived || notice.Kind == NoticeKind.ScanRefused)
                    Arrived(notice.Id!, notice.Kind == NoticeKind.ScanArrived);
                else
                    Tell(notice);
            // iOS does not let this part ask the whole network. The scan app looks for the Studio and writes down where it is.
            if (Application.platform == RuntimePlatform.IPhonePlayer && Time.unscaledTime > readAgain)
            {
                readAgain = Time.unscaledTime + 1;
                ReadTyped();
            }
            Connect();
            Draw();
        }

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
                var (me, address, typed, kind) = (identity, Address, Typed, Kind);
                search = Task.Run(() => Search(me, address, typed, kind));
            }
        }

        static Pairing? Search(Identity me, string? address, string? typed, DeviceKind kind)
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
                    return Core.Sync.Pairing.Connect(host, port, me, kind);
                }
                catch (IOException)
                {
                    // Pairing is not open there.
                }
            return null;
        }
    }
}
