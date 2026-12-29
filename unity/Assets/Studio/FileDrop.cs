using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using AOT;

namespace Vistara.Studio
{
    /// Files that are dropped on the window. Unity does not tell a built program about them. Only Windows for now.
    sealed class FileDrop : IDisposable
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        const int GetMessage = 3, Dropped = 0x233;

        delegate IntPtr Hook(int code, IntPtr wide, IntPtr message);
        delegate bool Visit(IntPtr window, IntPtr more);

        [StructLayout(LayoutKind.Sequential)]
        struct Message
        {
            public IntPtr Window;
            public uint Kind;
            public IntPtr Wide, Long;
            public uint Time;
            public int X, Y;
        }

        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int kind, Hook hook, IntPtr module, uint thread);
        [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wide, IntPtr message);
        [DllImport("user32")] static extern bool EnumThreadWindows(uint thread, Visit visit, IntPtr more);
        [DllImport("shell32")] static extern void DragAcceptFiles(IntPtr window, bool accept);
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? name, int length);
        [DllImport("shell32")] static extern void DragFinish(IntPtr drop);

        // Kept here, or they would be collected while Windows still calls them.
        static readonly Hook onMessage = OnMessage;
        static readonly Visit accept = Accept;
        static readonly List<string> dropped = new List<string>();
        readonly IntPtr hook;

        public FileDrop()
        {
            var thread = GetCurrentThreadId();
            hook = SetWindowsHookEx(GetMessage, onMessage, IntPtr.Zero, thread);
            EnumThreadWindows(thread, accept, IntPtr.Zero);
        }

        public void Dispose() => UnhookWindowsHookEx(hook);

        /// What was dropped since the last call.
        public string[] Take()
        {
            var files = dropped.ToArray();
            dropped.Clear();
            return files;
        }

        [MonoPInvokeCallback(typeof(Visit))]
        static bool Accept(IntPtr window, IntPtr more)
        {
            DragAcceptFiles(window, true);
            return true;
        }

        [MonoPInvokeCallback(typeof(Hook))]
        static IntPtr OnMessage(int code, IntPtr wide, IntPtr at)
        {
            // Wide is 1 when the message is taken away. Before that it is only looked at.
            if (code == 0 && wide == (IntPtr)1)
            {
                var message = Marshal.PtrToStructure<Message>(at);
                if (message.Kind == Dropped)
                {
                    var count = DragQueryFile(message.Wide, uint.MaxValue, null, 0);
                    for (uint i = 0; i < count; i++)
                    {
                        var name = new StringBuilder((int)DragQueryFile(message.Wide, i, null, 0) + 1);
                        DragQueryFile(message.Wide, i, name, name.Capacity);
                        dropped.Add(name.ToString());
                    }
                    DragFinish(message.Wide);
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wide, at);
        }
#else
        public string[] Take() => Array.Empty<string>();

        public void Dispose()
        {
        }
#endif
    }
}
