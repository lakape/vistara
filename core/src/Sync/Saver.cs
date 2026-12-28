using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Vistara.Core.Sync
{
    /// Saves on its own thread: the newest state once, however many there were in the meantime. A full disk is tried again.
    sealed class Saver : IDisposable
    {
        const int RetryMilliseconds = 3000;

        readonly AutoResetEvent changed = new AutoResetEvent(false);
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Action save;
        readonly Notices notices;
        readonly Thread thread;

        public Saver(Action save, Notices notices)
        {
            (this.save, this.notices) = (save, notices);
            thread = new Thread(Run) { IsBackground = true, Name = "Vistara saving" };
            thread.Start();
        }

        public void Changed() => changed.Set();

        void Run()
        {
            var handles = new WaitHandle[] { stop, changed };
            while (true)
            {
                var last = WaitHandle.WaitAny(handles) == 0;
                while (!TrySave() && !last)
                    last = stop.WaitOne(RetryMilliseconds);
                if (last)
                    return;
            }
        }

        bool TrySave()
        {
            try
            {
                save();
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                notices.Add(new Notice(NoticeKind.StorageFailed));
                return false;
            }
        }

        /// Saves a last time.
        public void Dispose()
        {
            stop.Set();
            thread.Join();
        }
    }

    /// The assets a project uses and its folder does not have. Looks at the disk once a second, or when the project has changed.
    sealed class AssetsToGet
    {
        const int FreshMilliseconds = 1000;

        readonly ProjectFolder folder;
        readonly SharedProject shared;
        (Project? Project, long At, string[] Names) found = (null, 0, Array.Empty<string>());

        public AssetsToGet(ProjectFolder folder, SharedProject shared) => (this.folder, this.shared) = (folder, shared);

        public IEnumerable<string> Names()
        {
            lock (folder)
            {
                var project = shared.Project;
                if (found.Project != project || Clock.Milliseconds - found.At > FreshMilliseconds)
                    found = (project, Clock.Milliseconds, Transfer.MissingAssets(project, folder).ToArray());
                return found.Names;
            }
        }
    }
}
