using System.Runtime.ExceptionServices;

namespace Sukod.Core;

/// <summary>Runs work that can get stuck in slow system calls, and still stops quickly.</summary>
internal static class Workers
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>Lets workers hand over what they already have, while still returning well within a second.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(300);

    /// <summary>Starts on its own thread, because a busy thread pool would delay a cancel.</summary>
    public static Task<T> Start<T>(Func<T> run) =>
        Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Runs the same work on several threads and returns when all are done, or shortly after a cancel.
    /// Threads can still be running then, so the caller has to ignore what they do later. Rethrows the first error.
    /// </summary>
    public static void Run(int count, Action work, Action report, CancellationToken cancel)
    {
        // not disposed, because a late thread can still set it
        var finished = new ManualResetEvent(false);
        ExceptionDispatchInfo? error = null;
        var running = count;
        for (var i = 0; i < count; i++)
        {
            new Thread(() =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref error, ExceptionDispatchInfo.Capture(ex), null);
                    finished.Set();
                }

                if (Interlocked.Decrement(ref running) == 0)
                    finished.Set();
            }) { IsBackground = true, Name = "Sukod worker" }.Start();
        }

        while (WaitHandle.WaitAny([finished, cancel.WaitHandle], ReportEvery) == WaitHandle.WaitTimeout)
            report();
        finished.WaitOne(CancelGrace);
        Volatile.Read(ref error)?.Throw();
    }
}
