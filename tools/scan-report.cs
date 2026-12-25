#:project ../src/Sukod.Windows/Sukod.Windows.csproj
#:property TargetFramework=net10.0-windows
#:property PublishAot=false

// Scans the system drive the same way the app does, then runs the test that needs administrator rights.
// Reports numbers only, never names. It reads, and writes nothing but its report and the test's own temp folder.
//   dotnet build tests/Sukod.Tests -c Release
//   dotnet run tools/scan-report.cs              asks once for administrator rights
//   dotnet run tools/scan-report.cs -- --limited uses the rights it has
// The report is also in sukod-scan-report.txt in the temp folder.
using System.Diagnostics;
using System.Text.RegularExpressions;
using Sukod.Core;
using Sukod.Windows;

var root = Path.GetPathRoot(Environment.SystemDirectory)!;
var platform = WindowsPlatform.FromArguments(args);
if (args.Length == 0)
{
    var answer = await platform.RequestAccessAsync(AccessMode.Full, root);
    Console.WriteLine($"access: {answer}");
    if (answer != AccessRequestResult.Granted)
        return;
}

var report = Path.Join(Path.GetTempPath(), "sukod-scan-report.txt");
File.Delete(report);
try
{
    var full = platform.GetAccessModes().Single(mode => mode.Mode == AccessMode.Full);
    var access = full.State == AccessState.Granted ? AccessMode.Full : AccessMode.Standard;
    var path = platform.StartupScanPath ?? root;
    Console.WriteLine("scanning, this can take a few minutes");
    var result = await Scanner.ScanAsync(
        new ScanRequest(path, access, platform.CreateLister(access), platform.GetUsage(path)), null, CancellationToken.None);
    Write($"""
        administrator: {Environment.IsPrivilegedProcess}, full access: {full.State}, scanned as: {result.Mode}
        started with a scan path: {platform.StartupScanPath is not null}
        files: {result.Tree.FileCount(FileTree.Root):N0}, folders: {result.Tree.FolderCount(FileTree.Root):N0}
        size: {result.Tree.Size(FileTree.Root):N0}, on disk: {result.FoundOnDisk:N0}
        used on the drive: {result.Usage?.Used:N0}, unaccounted: {result.Unaccounted:N0}
        unreadable: {result.Issues.Count:N0} {string.Join(", ", result.Issues.GroupBy(i => i.Reason).Select(g => $"{g.Key} {g.Count():N0}"))}
        seconds: {result.Duration.TotalSeconds:N1}, peak memory in MB: {Process.GetCurrentProcess().PeakWorkingSet64 >> 20:N0}

        """);
    Write(RunAdminTest());
}
catch (Exception e)
{
    // only the type, because messages can hold paths
    Write($"failed: {e.GetType().Name} 0x{e.HResult:X8}\n");
}

void Write(string text)
{
    Console.Write(text);
    File.AppendAllText(report, text);
}

static string RunAdminTest()
{
    var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
    var tests = Path.GetFullPath(Path.Join(tools, @"..\tests\Sukod.Tests\bin\Release\net10.0-windows\Sukod.Tests.exe"));
    if (!File.Exists(tests))
        return "administrator test: build the tests first\n";
    using var process = Process.Start(new ProcessStartInfo(
        tests, ["--filter-method", "*Full_access_reads_folders_that_deny_it", "--no-ansi", "--no-progress"])
    {
        RedirectStandardOutput = true,
    })!;
    // the rest of the output has paths in it
    var counts = Regex.Matches(process.StandardOutput.ReadToEnd(), @"\b(total|failed|succeeded|skipped): \d+");
    process.WaitForExit();
    return $"administrator test: {string.Join(", ", counts.Select(count => count.Value))}, exit code {process.ExitCode}\n";
}
