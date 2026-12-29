using System.Diagnostics;

namespace Sukod.Tests;

/// <summary>Limits that tell a real fault from a busy PC: that one is slow now and then, a fault most of the time.</summary>
public static class Timing
{
    /// <summary>Fails when more than two of five tries are slow. Stops as soon as that is decided.</summary>
    public static async Task CheckAsync(Func<Task<(bool IsQuick, string Times)>> attempt)
    {
        var (quick, slow) = (0, new List<string>());
        while (quick < 3 && slow.Count < 3)
        {
            var (isQuick, times) = await attempt();
            TestContext.Current.TestOutputHelper?.WriteLine($"{(isQuick ? "Quick" : "Slow")}: {times}");
            if (isQuick)
                quick++;
            else
                slow.Add(times);
        }

        Assert.True(slow.Count < 3, $"Too slow three times: {string.Join("; ", slow)}");
    }

    /// <summary>The attempt returns milliseconds.</summary>
    public static Task WithinASecondAsync(Func<Task<long>> attempt) => CheckAsync(async () =>
    {
        var time = await attempt();
        return (time <= 1000, $"{time} ms");
    });

    /// <summary>
    /// Milliseconds from a cancel to the end of a task. Measured on the thread that ends it, because the test itself
    /// can wait much longer for its turn when many tests run.
    /// </summary>
    public static async Task<long> CancelAndTimeAsync(this CancellationTokenSource cancel, Task running)
    {
        var clock = Stopwatch.StartNew();
        var time = running.ContinueWith(
            _ => clock.ElapsedMilliseconds, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        cancel.Cancel();
        // without a limit, a task that never ends would stop all tests
        return await time.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
