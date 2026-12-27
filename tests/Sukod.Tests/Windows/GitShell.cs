using System.Diagnostics;

namespace Sukod.Tests.Windows;

/// <summary>Runs shell scripts with the sh that comes with Git, because Windows has none.</summary>
internal static class GitShell
{
    private static readonly string Program =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "sh.exe");

    public static async Task<(int Status, string Output)> RunAsync(string[] arguments, params (string Name, string Value)[] variables)
    {
        // on GitHub it is always there, and a test that is left out unnoticed proves nothing
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            Assert.SkipUnless(File.Exists(Program), "needs Git for Windows");
        var start = new ProcessStartInfo(Program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (name, value) in variables)
            start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, output + await errors);
    }
}
