using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>A new, uniquely named folder that is deleted again after the test.</summary>
public sealed class TestFolder : IDisposable
{
    private const string Prefix = "sukod-test-";

    private readonly List<string> _junctions = [];

    public TestFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Creates a file and its folders. Names are used as they are, even ones Windows would change.</summary>
    public string File(string name, int size, FileAttributes attributes = FileAttributes.Normal)
    {
        var path = System.IO.Path.Join(Path, name);
        var exact = @"\\?\" + path;
        Directory.CreateDirectory(exact[..exact.LastIndexOf('\\')]);
        System.IO.File.WriteAllBytes(exact, new byte[size]);
        System.IO.File.SetAttributes(exact, attributes);
        return path;
    }

    public string Folder(string name, FileAttributes attributes = FileAttributes.Normal)
    {
        var path = System.IO.Path.Join(Path, name);
        Directory.CreateDirectory(@"\\?\" + path).Attributes |= attributes;
        return path;
    }

    /// <summary>Junctions need no special rights, unlike symbolic links.</summary>
    public string Junction(string name, string target)
    {
        var path = System.IO.Path.Join(Path, name);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", path, target])
        {
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _junctions.Add(path);
        return path;
    }

    /// <summary>The same path with short names, such as PROGRA~1. Skips the test on a drive without them.</summary>
    public static string ShortPath(string path)
    {
        var name = new StringBuilder(1000);
        Assert.NotEqual(0u, GetShortPathNameW(path, name, (uint)name.Capacity));
        Assert.SkipWhen(System.IO.Path.GetFileName(name.ToString()) == System.IO.Path.GetFileName(path), "This drive has no short names.");
        return name.ToString();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder name, uint size);

    public void Dispose()
    {
        var parent = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetTempPath());
        Assert.Equal(parent, System.IO.Path.GetDirectoryName(Path));
        Assert.StartsWith(Prefix, System.IO.Path.GetFileName(Path));
        // only the junction itself; a recursive delete fails on junctions in long paths
        foreach (var junction in _junctions)
        {
            if (Directory.Exists(junction))
                Directory.Delete(junction);
        }

        Directory.Delete(@"\\?\" + Path, recursive: true);
    }
}

public static class CancelTimer
{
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
        return await time;
    }
}

/// <summary>Lists whatever a test wants, without a disk.</summary>
public sealed class FakeLister(Action<string, List<NewEntry>, List<ScanIssue>, CancellationToken> list) : IFileLister
{
    public bool ReportsSizeOnDisk { get; init; }

    public Func<string, Stream> Open { get; init; } = _ => throw new NotSupportedException();

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel) =>
        list(folder, entries, issues, cancel);

    public Stream OpenRead(string path) => Open(path);
}
