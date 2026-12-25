namespace Sukod.Core;

/// <summary>Runs work that can get stuck in slow system calls, and still stops quickly.</summary>
internal static class Workers
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>Lets workers hand over what they already have, while still returning well within a second.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Runs the same work on several threads and returns when all are done, or shortly after a cancel.
    /// Threads can still be running then, so the caller has to ignore what they do later. Rethrows the first error.
    /// </summary>
    public static async Task RunAsync(int count, Action work, Action report, CancellationToken cancel)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    finished.TrySetException(ex);
                }

                if (Interlocked.Decrement(ref running) == 0)
                    finished.TrySetResult();
            }) { IsBackground = true, Name = "Sukod worker" }.Start();
        }

        while (!finished.Task.IsCompleted && !cancel.IsCancellationRequested)
        {
            await Task.WhenAny(finished.Task, Task.Delay(ReportEvery, cancel)).ConfigureAwait(false);
            report();
        }

        await Task.WhenAny(finished.Task, Task.Delay(CancelGrace, CancellationToken.None)).ConfigureAwait(false);
        if (finished.Task.IsCompleted)
            await finished.Task.ConfigureAwait(false);
    }
}
