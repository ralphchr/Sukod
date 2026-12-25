using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;

namespace Sukod.Tests;

public partial class PortableListerTests
{
    private readonly PortableLister _lister = new();

    [Fact]
    public void A_link_that_cannot_be_opened_still_counts_as_a_link()
    {
        using var folder = new TestFolder();
        folder.File(@"target\inside", 5);
        var junction = folder.Junction("junction", Path.Join(folder.Path, "target"));
        // without the right to synchronize, the junction is visible but can't be opened
        Icacls(junction, "/deny", "*S-1-1-0:(S)");
        try
        {
            var (entries, issues) = List(folder.Path);

            Assert.Equal(EntryFlags.Folder | EntryFlags.Link | EntryFlags.Unreadable, entries["junction"].Flags);
            Assert.Equal(junction, Assert.Single(issues).Path);
        }
        finally
        {
            Icacls(junction, "/remove:d", "*S-1-1-0");
        }
    }

    [Fact]
    public void An_invalid_date_does_not_hide_the_other_files()
    {
        using var folder = new TestFolder();
        folder.File("a", 1);
        var odd = folder.File("b", 2);
        folder.File("c", 3);
        using (var handle = File.OpenHandle(odd, FileMode.Open, FileAccess.ReadWrite))
        {
            var afterYear9999 = long.MaxValue;
            Assert.True(SetFileTime(handle, 0, 0, ref afterYear9999));
        }

        var (entries, issues) = List(folder.Path);

        Assert.Equal(["a", "b", "c"], entries.Keys.Order());
        Assert.Equal((2, 0u), (entries["b"].Size, entries["b"].Modified));
        Assert.Equal(odd, Assert.Single(issues).Path);
    }

    [Fact]
    public void Cloud_only_files_are_marked_and_never_opened()
    {
        using var folder = new TestFolder();
        var online = folder.File("online", 4, FileAttributes.Offline);
        var local = folder.File("local", 4);

        var (entries, _) = List(folder.Path);

        Assert.True(entries["online"].Flags.HasFlag(EntryFlags.CloudOnly));
        Assert.False(entries["local"].Flags.HasFlag(EntryFlags.CloudOnly));
        Assert.Throws<IOException>(() => _lister.OpenRead(online));
        using var stream = _lister.OpenRead(local);
        Assert.Equal(4, stream.Length);
    }

    private (Dictionary<string, NewEntry> Entries, List<ScanIssue> Issues) List(string folder)
    {
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        _lister.List(folder, entries, issues, TestContext.Current.CancellationToken);
        return (entries.ToDictionary(entry => entry.Name), issues);
    }

    // /L changes the link itself, not its target
    private static void Icacls(string path, string change, string who)
    {
        using var process = Process.Start(new ProcessStartInfo("icacls.exe", [path, change, who, "/L"])
        {
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileTime(SafeFileHandle file, nint created, nint accessed, ref long modified);

    [Fact]
    public void Reads_one_entry_like_the_whole_folder()
    {
        using var folder = new TestFolder();
        folder.File("hidden", 5, FileAttributes.Hidden);
        folder.Folder("inside");
        IFileLister lister = new PortableLister();
        var entries = new List<NewEntry>();
        lister.List(folder.Path, entries, [], TestContext.Current.CancellationToken);

        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(entry, Read(lister, entry.Name)));
        Assert.Null(Read(lister, "HIDDEN"));
        Assert.Null(Read(lister, "gone"));

        var incomplete = new FakeLister((path, _, issues, _) => issues.Add(new ScanIssue(path, IssueReason.ReadError, "partial")));
        Assert.Throws<IOException>(() => Read(incomplete, "hidden"));
        var unknown = new FakeLister((path, found, issues, _) =>
        {
            found.AddRange(entries);
            issues.Add(new ScanIssue(Path.Join(path, "hidden"), IssueReason.ReadError, "no details"));
        });
        Assert.Throws<IOException>(() => Read(unknown, "hidden"));
        Assert.NotNull(Read(unknown, "inside"));

        NewEntry? Read(IFileLister from, string name) => from.Read(folder.Path, name, TestContext.Current.CancellationToken);
    }
}
