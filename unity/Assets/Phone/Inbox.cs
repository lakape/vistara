using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using Vistara.App;

namespace Vistara.Phone
{
    /// Copies of files that another app has shared or that the user has chosen. Door.java, on an iPhone Door.mm, puts each lot into a folder "<time>-<purpose>".
    static class Inbox
    {
        public const string Piece = "piece", Cover = "cover", Photos = "photos";

        /// On an iPhone this is a part of the scan app, which pairs with the Studio and has a way of its own for photos of rooms.
        public static bool IsPart => Application.platform == RuntimePlatform.IPhonePlayer;

        static string arrived = "", taken = "";

        public static void Begin(string home)
        {
            (arrived, taken) = (Path.Combine(home, "inbox"), Path.Combine(home, "taken"));
            // Whatever ended the app while this was being read must not end it again.
            Forget();
        }

        static void Forget()
        {
            if (Directory.Exists(taken))
                Directory.Delete(taken, true);
        }

        static string[] Lots() => Directory.Exists(arrived)
            ? Directory.GetDirectories(arrived).Where(d => !d.EndsWith(".part")).OrderBy(d => d, StringComparer.Ordinal).ToArray() : Array.Empty<string>();

        /// A folder with photos of rooms. Whoever calls this moves it away.
        public static string? TakePhotos() => Lots().FirstOrDefault(l => l.EndsWith("-" + Photos));

        /// The next file. It is there until the one after it is taken.
        public static (string File, string Purpose)? Take()
        {
            foreach (var lot in Lots().Where(l => !l.EndsWith("-" + Photos)))
            {
                var file = Directory.GetFiles(lot).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
                if (file == null)
                {
                    Directory.Delete(lot);
                    continue;
                }
                Forget();
                Directory.CreateDirectory(taken);
                var to = Path.Combine(taken, Path.GetFileName(file));
                File.Move(file, to);
                return (to, lot.Substring(lot.LastIndexOf('-') + 1));
            }
            return null;
        }

        /// Opens the dialog of the system for files.
        public static void Choose(string purpose)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = Activity();
            using var intent = new AndroidJavaObject("android.content.Intent", "org.vistara.app.CHOOSE");
            intent.Call<AndroidJavaObject>("setClassName", Application.identifier, "org.vistara.app.Door").Dispose();
            intent.Call<AndroidJavaObject>("putExtra", "purpose", purpose).Dispose();
            activity.Call("startActivity", intent);
#elif UNITY_IOS && !UNITY_EDITOR
            VistaraChoose(purpose, Texts.Get("phone.choose.photos"), Texts.Get("phone.choose.files"), purpose == Piece ? Texts.Get("phone.choose.link") : null, Texts.Get("scan.close"));
#endif
        }

        /// False if there is no app for the camera.
        public static bool OpenCamera()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var activity = Activity();
                using var intent = new AndroidJavaObject("android.content.Intent", "android.media.action.STILL_IMAGE_CAMERA");
                activity.Call("startActivity", intent);
            }
            catch (AndroidJavaException)
            {
                return false;
            }
#endif
            return true;
        }

        public static byte[]? FromWebP(byte[] picture)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var door = new AndroidJavaClass("org.vistara.app.Door");
            // Java has no other bytes.
            var signed = new sbyte[picture.Length];
            Buffer.BlockCopy(picture, 0, signed, 0, signed.Length);
            return (byte[]?)(Array?)door.CallStatic<sbyte[]>("fromWebP", signed);
#elif UNITY_IOS && !UNITY_EDITOR
            var bytes = VistaraFromWebP(picture, picture.Length, out var size);
            if (bytes == IntPtr.Zero)
                return null;
            var png = new byte[size];
            Marshal.Copy(bytes, png, 0, size);
            VistaraFree(bytes);
            return png;
#else
            return null;
#endif
        }

        /// Opens the share sheet of the system for an exported file.
        public static bool Share(string path, string mime)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = Activity();
            using var door = new AndroidJavaClass("org.vistara.app.Door");
            return door.CallStatic<bool>("share", activity, path, mime);
#elif UNITY_IOS && !UNITY_EDITOR
            return VistaraShare(path);
#else
            return File.Exists(path);
#endif
        }

        /// In pixels of the screen.
        public static int UnderKeyboard()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = Activity();
            using var door = new AndroidJavaClass("org.vistara.app.Door");
            return door.CallStatic<int>("underKeyboard", activity);
#elif UNITY_IOS && !UNITY_EDITOR
            return VistaraUnderKeyboard();
#else
            return 0;
#endif
        }

        /// Like the home button: the app stays as it is. On an iPhone back to the scans.
        public static void Leave()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = Activity();
            activity.Call<bool>("moveTaskToBack", true);
#elif UNITY_IOS && !UNITY_EDITOR
            VistaraLeave();
#endif
        }

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")]
        static extern void VistaraChoose(string purpose, string photos, string files, string? link, string cancel);
        [DllImport("__Internal")]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool VistaraShare(string path);
        [DllImport("__Internal")]
        static extern int VistaraUnderKeyboard();
        [DllImport("__Internal")]
        static extern IntPtr VistaraFromWebP(byte[] picture, int length, out int size);
        [DllImport("__Internal")]
        static extern void VistaraFree(IntPtr bytes);
        [DllImport("__Internal")]
        static extern void VistaraLeave();
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        static AndroidJavaObject Activity()
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            return player.GetStatic<AndroidJavaObject>("currentActivity");
        }
#endif
    }
}
