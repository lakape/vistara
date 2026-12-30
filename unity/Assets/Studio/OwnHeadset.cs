using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Vistara.Core.Sync;
using Vistara.Headset;

namespace Vistara.Studio
{
    /// The VR app on this computer, as a second program that shows the open project in a headset connected to it.
    sealed class OwnHeadset : IDisposable
    {
        /// OpenXR for Unity has no other computers.
        public static bool IsPossible => Application.platform == RuntimePlatform.WindowsPlayer;

        /// "Vistara_Data" lies beside "Vistara.exe". Asking the process itself ("MainModule") reads every loaded library, and Mono crashed on those of a real headset.
        static string Program => Application.dataPath[..^"_Data".Length] + ".exe";

        readonly Process program;

        public OwnHeadset(StudioServer server)
        {
            server.PairHere(Identity.Open(Path.Combine(Starter.Home, "identity")));
            program = Process.Start(new ProcessStartInfo(Program)
            {
                // With the log of the Studio both would write into the same file. With Direct3D 12 it crashed on the first picture.
                Arguments = $"{Starter.Argument} {server.Port} -force-d3d11 -screen-width 960 -screen-height 600 -screen-fullscreen 0 -logFile \"{Path.Combine(Application.persistentDataPath, "Vr.log")}\"",
                UseShellExecute = false,
            })!;
        }

        public bool HasEnded => program.HasExited;
        public bool HasFailed => program.HasExited && program.ExitCode != 0;
        public bool FoundNone => program.HasExited && program.ExitCode == Starter.NoHeadset;

        public void Dispose()
        {
            if (!program.HasExited)
                program.CloseMainWindow();
            program.Dispose();
        }
    }
}