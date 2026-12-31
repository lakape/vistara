using System;
using System.Threading;
using System.Threading.Tasks;

namespace Vistara.App
{
    /// Long work beside the frames. One thing after the other on a single thread, so it needs little memory and leaves the processor to the picture.
    static class Aside
    {
        static readonly SemaphoreSlim Turn = new SemaphoreSlim(1);

        /// What has begun is finished. What still waits is given up as soon as stop says so.
        public static async Task<T> Run<T>(Func<T> work, CancellationToken stop = default)
        {
            await Turn.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                return await Task.Factory.StartNew(() =>
                {
                    Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                    return work();
                }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
            }
            finally
            {
                Turn.Release();
            }
        }
    }
}