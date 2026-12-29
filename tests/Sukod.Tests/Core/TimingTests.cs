namespace Sukod.Tests;

public class TimingTests
{
    [Theory]
    [InlineData("qqq", true)]
    [InlineData("sqsqq", true)]
    [InlineData("sss", false)]
    [InlineData("qsqss", false)]
    public async Task More_than_two_slow_tries_fail_and_each_one_is_written_down(string tries, bool isFine)
    {
        var at = 0;
        var check = Timing.CheckAsync(() => Task.FromResult((tries[at++] == 'q', $"try {at}")));

        if (isFine)
            await check;
        else
            Assert.Contains($"try {tries.Length}", (await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => check)).Message);

        Assert.Equal(tries.Length, at);
        Assert.Equal(
            tries.Select((kind, i) => $"{(kind == 'q' ? "Quick" : "Slow")}: try {i + 1}"),
            TestContext.Current.TestOutputHelper!.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
