using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;

namespace Vistara.Headset
{
    /// The first thing that runs. The program on a computer is the Studio, and with "--vr <port of the Studio>" the VR app that the computer draws.
    public sealed class Starter : MonoBehaviour
    {
        public const string Argument = "--vr";
        /// What the program ends with if there is no headset.
        public const int NoHeadset = 3;
        /// Its own key and its own copies, beside those of the Studio.
        public static string Home => Path.Combine(Application.persistentDataPath, "vr");

        IEnumerator Start()
        {
            var words = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(words, Argument);
            if (at < 0 || at + 1 >= words.Length || !ushort.TryParse(words[at + 1], out var port))
            {
                SceneManager.LoadScene("Studio");
                yield break;
            }
            var manager = XRGeneralSettings.Instance == null ? null : XRGeneralSettings.Instance.Manager;
            if (manager != null)
                yield return manager.InitializeLoader();
            if (manager == null || manager.activeLoader == null)
            {
                Application.Quit(NoHeadset);
                yield break;
            }
            manager.StartSubsystems();
            Application.quitting += () =>
            {
                manager.StopSubsystems();
                manager.DeinitializeLoader();
            };
            (HeadsetApp.Home, HeadsetApp.Address) = (Home, $"127.0.0.1:{port}");
            SceneManager.LoadScene("Headset");
        }
    }
}