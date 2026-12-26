using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Sukod.Tests;

internal static class Wait
{
    /// <summary>Waits while the interface goes on. Fails after a while, so a missing step never hangs the whole run.</summary>
    public static async Task UntilAsync(Func<bool> done, [CallerArgumentExpression(nameof(done))] string condition = "")
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"Waited too long for {condition}");
            await Task.Delay(10);
        }
    }
}
