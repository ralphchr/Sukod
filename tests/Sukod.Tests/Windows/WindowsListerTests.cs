using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests.Windows;

public sealed class WindowsListerTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static Dictionary<string, NewEntry> List(string folder, WindowsLister? lister = null)
    {
        List<NewEntry> entries = [];
        List<ScanIssue> issues = [];
        (lister ?? new WindowsLister()).List(folder, entries, issues, TestContext.Current.CancellationToken);
        Assert.Empty(issues);
        return entries.ToDictionary(entry => entry.Name);
    }

    private static NewEntry? Read(string folder, string name, WindowsLister? lister = null) =>
        (lister ?? new WindowsLister()).Read(folder, name, TestContext.Current.CancellationToken);

    /// <summary>Every path below a folder, joined the same way the scan does it.</summary>
    private static IEnumerable<string> Walk(string folder)
    {
        foreach (var entry in List(folder).Values)
        {
            var path = $@"{folder}\{entry.Name}";
            yield return path;
            if ((entry.Flags & (EntryFlags.Folder | EntryFlags.Link)) == EntryFlags.Folder)
                foreach (var inside in Walk(path))
                    yield return inside;
        }
    }

    [Fact]
    public void Finds_every_file_at_any_depth_whatever_its_name()
    {
        string[] names = [".dotfile", "ends in dot.", "ends in space ", "日本語 📁", "broken \uD800 name", "[a] {b} %20"];
        var folders = new List<string> { _folder.Folder("deep") };
        while (folders[^1].Length < 700)
            folders.Add(_folder.Folder($@"{folders[^1][(_folder.Path.Length + 1)..]}\{new string('d', 90)}."));
        var files = folders.SelectMany(folder => names.Select(name =>
            _folder.File(folder[(_folder.Path.Length + 1)..] + @"\" + name, 1))).ToList();

        Assert.Equal(folders.Concat(files).Order(), Walk(_folder.Path).Order());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Reports_flags_sizes_and_dates_on_every_kind_of_file_system(int layout)
    {
        _folder.Folder("folder");
        _folder.File("plain", 5000);
        _folder.File("hidden", 1, FileAttributes.Hidden);
        _folder.File("system", 1, FileAttributes.System);
        _folder.File("protected", 1, FileAttributes.Hidden | FileAttributes.System);
        _folder.File("read-only", 1, FileAttributes.ReadOnly);
        _folder.Junction("junction", _folder["folder"]);
        File.SetLastWriteTimeUtc(_folder["plain"], new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        var entries = List(_folder.Path, new WindowsLister { FirstLayout = layout });

        Assert.Equal(EntryFlags.Folder, entries["folder"].Flags);
        Assert.Equal(EntryFlags.None, entries["plain"].Flags);
        Assert.Equal(EntryFlags.Hidden, entries["hidden"].Flags);
        Assert.Equal(EntryFlags.System, entries["system"].Flags);
        Assert.Equal(EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected, entries["protected"].Flags);
        Assert.Equal(EntryFlags.None, entries["read-only"].Flags);
        Assert.Equal(EntryFlags.Folder | EntryFlags.Link, entries["junction"].Flags);
        Assert.Equal(7, entries.Count);
        Assert.Equal(5000, entries["plain"].Size);
        Assert.InRange(entries["plain"].Allocated, 5000, 1 << 20);
        Assert.Equal(FileTree.ToSeconds(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc)), entries["plain"].Modified);
    }

    [Fact]
    public async Task An_empty_file_with_a_very_old_date_is_not_an_unknown_one()
    {
        File.SetLastWriteTimeUtc(_folder.File("old", 0), new DateTime(1965, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        foreach (var lister in new IFileLister[] { new WindowsLister(), new PortableLister() })
        {
            var scan = await Scanner.ScanAsync(
                new ScanRequest(_folder.Path, AccessMode.Standard, lister), null, TestContext.Current.CancellationToken);
            Assert.False(scan.Tree.HasUnknownSize(1));
            Assert.False(scan.Tree.FindIncomplete().HasAnySet());
            Assert.Equal(1970, scan.Tree.Modified(1)?.Year);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Hard_links_share_an_id_and_other_files_do_not(int layout)
    {
        _folder.File("one", 10);
        _folder.File("other", 10);
        _folder.HardLink("two", _folder["one"]);

        var entries = List(_folder.Path, new WindowsLister { FirstLayout = layout });

        Assert.Equal(entries["one"].FileId, entries["two"].FileId);
        Assert.NotEqual(entries["one"].FileId, entries["other"].FileId);
        Assert.NotEqual(UInt128.Zero, entries["one"].FileId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Reading_one_entry_gives_the_same_as_the_list(int layout)
    {
        _folder.File("plain", 5000);
        _folder.File("empty");
        _folder.File("hidden", 1, FileAttributes.Hidden);
        _folder.File("system", 1, FileAttributes.System);
        _folder.File("read-only", 1, FileAttributes.ReadOnly);
        _folder.File("dot", 1);
        _folder.File("dot.", 2);
        _folder.File("dot ", 3);
        _folder.HardLink("other name", _folder["plain"]);
        _folder.Junction("junction", _folder.Folder("folder"));
        _folder.File(new string('l', 250), 1);
        var deep = _folder.Folder(@$"{new string('a', 200)}\{new string('b', 200)}");
        _folder.File(deep[(_folder.Path.Length + 1)..] + @"\file", 4);
        var lister = new WindowsLister { FirstLayout = layout };

        foreach (var folder in (string[])[_folder.Path, deep])
        {
            var all = List(folder, lister);
            Assert.All(all, entry => Assert.Equal(entry.Value, Read(folder, entry.Key, lister)));
        }

        Assert.Equal(13, List(_folder.Path, lister).Count);
    }

    [Fact]
    public void Reading_one_entry_only_accepts_the_exact_name()
    {
        _folder.File("File with a long name.txt", 1);
        _folder.File("odd", 1);

        foreach (var name in (string[])["file with a long name.txt", "FILEWI~1.TXT", "odd.", "odd ", "o*", "?dd", "o<", "missing"])
            Assert.Null(Read(_folder.Path, name));
        Assert.Throws<ArgumentException>(() => Read(_folder.Path, ""));
    }

    [Fact]
    public void Reading_one_entry_tells_letter_case_apart_where_the_folder_does()
    {
        var folder = _folder.Folder("sensitive");
        Assert.SkipUnless(TestFolder.TryRun("fsutil", "file", "setCaseSensitiveInfo", folder, "enable"), "Not supported here.");
        _folder.File(@"sensitive\name", 1);
        _folder.File(@"sensitive\NAME", 2);

        Assert.Equal(1, Read(folder, "name")!.Value.Size);
        Assert.Equal(2, Read(folder, "NAME")!.Value.Size);
        Assert.Null(Read(folder, "Name"));
    }

    [Fact]
    public void Size_on_disk_is_right_for_compressed_and_sparse_files()
    {
        const int size = 1 << 20;
        foreach (var name in (string[])["plain", "compressed", "system-compressed", "sparse"])
            File.WriteAllBytes(_folder[name], Enumerable.Range(0, size).Select(i => (byte)(i / 64)).ToArray());
        TestFolder.Run("compact", "/c", _folder["compressed"]);
        TestFolder.Run("compact", "/c", "/exe:xpress4k", _folder["system-compressed"]);
        TestFolder.Run("fsutil", "sparse", "setflag", _folder["sparse"]);
        TestFolder.Run("fsutil", "sparse", "setrange", _folder["sparse"], "0", (size / 2).ToString());

        var entries = List(_folder.Path);

        Assert.All(entries.Values, entry => Assert.Equal(size, entry.Size));
        Assert.Equal(size, entries["plain"].Allocated);
        Assert.InRange(entries["compressed"].Allocated, 1, size / 2);
        Assert.InRange(entries["system-compressed"].Allocated, 1, size / 2);
        Assert.Equal(size / 2, entries["sparse"].Allocated);
        Assert.All(entries, entry => Assert.Equal(entry.Value, Read(_folder.Path, entry.Key)));
    }

    [Fact]
    public void An_unreadable_or_missing_folder_throws()
    {
        var folder = new DirectoryInfo(_folder.Folder("private"));
        var rule = new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = folder.GetAccessControl();
        security.AddAccessRule(rule);
        folder.SetAccessControl(security);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => List(folder.FullName));
            Assert.Throws<UnauthorizedAccessException>(() => Read(folder.FullName, "anything"));
        }
        finally
        {
            security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }

        Assert.Empty(List(folder.FullName));
        Assert.Throws<DirectoryNotFoundException>(() => List(_folder["missing"]));
        Assert.Throws<DirectoryNotFoundException>(() => List(_folder[@"missing\folder"]));
        Assert.Throws<DirectoryNotFoundException>(() => Read(_folder["missing"], "anything"));
    }

    [Fact]
    public void Cancelling_stops_in_the_middle_of_a_huge_folder()
    {
        for (var i = 0; i < 3000; i++)
            _folder.File($"file with a rather long name {i:D8}");
        using var cancel = new CancellationTokenSource();
        var entries = new List<NewEntry>();
        var lister = new WindowsLister { AfterBlock = cancel.Cancel };

        Assert.Throws<OperationCanceledException>(() => lister.List(_folder.Path, entries, [], cancel.Token));

        Assert.InRange(entries.Count, 1, 2999);
        Assert.Equal(3000, List(_folder.Path).Count);
    }

    [Fact]
    public void Reading_a_file_locks_nobody_out_and_does_not_follow_links()
    {
        var path = _folder.File("data ", 100);
        _folder.Junction("link", _folder.Folder("folder"));
        var lister = new WindowsLister();
        using (var writer = new FileStream(
                   @"\\?\" + path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = lister.OpenRead(path))
        {
            writer.WriteByte(7);
            writer.Flush();
            Assert.Equal(7, reader.ReadByte());
            File.Move(@"\\?\" + path, @"\\?\" + path + "moved");
            Assert.Equal(99, reader.Read(new byte[200]));
        }

        Assert.Throws<IOException>(() => lister.OpenRead(_folder["link"]));
        Assert.Throws<FileNotFoundException>(() => lister.OpenRead(path));
    }

    [Fact]
    public void Cloud_files_are_listed_but_never_downloaded()
    {
        var path = _folder.Folder("cloud");
        using var cloud = new CloudFolder(path);
        cloud.Placeholder("online", 123_456);
        cloud.Placeholder("unfilled", 0, FileAttributes.Directory);
        File.WriteAllText(path + @"\local", "here");

        var before = List(path);

        Assert.Equal(EntryFlags.CloudOnly, before["online"].Flags);
        Assert.Equal(123_456, before["online"].Size);
        Assert.Equal(0, before["online"].Allocated);
        Assert.Equal(EntryFlags.Folder, before["unfilled"].Flags);
        Assert.Equal(EntryFlags.None, before["local"].Flags);
        // nobody can fill this folder in, so it must fail instead of looking empty
        Assert.Throws<IOException>(() => List(path + @"\unfilled"));
        var error = Assert.Throws<IOException>(() => new WindowsLister().OpenRead(path + @"\online"));
        Assert.Contains("(395)", error.Message);
        Assert.Equal(before["online"], Read(path, "online"));
        Assert.Equal(before["online"], List(path)["online"]);
    }

    [Fact]
    public void A_link_that_cannot_be_opened_still_counts_as_a_link()
    {
        _folder.Junction("junction", _folder.Folder("target"));
        // without the right to synchronize, the junction is visible but can't be opened; /L is the link itself
        TestFolder.Run("icacls", _folder["junction"], "/deny", "*S-1-1-0:(S)", "/L", "/Q");
        try
        {
            Assert.Equal(EntryFlags.Folder | EntryFlags.Link, List(_folder.Path)["junction"].Flags);
        }
        finally
        {
            TestFolder.Run("icacls", _folder["junction"], "/remove:d", "*S-1-1-0", "/L", "/Q");
        }
    }

    [Fact]
    public void An_invalid_date_does_not_hide_the_other_files()
    {
        _folder.File("a", 1);
        var odd = _folder.File("b", 2);
        _folder.File("c", 3);
        using (var handle = File.OpenHandle(odd, FileMode.Open, FileAccess.ReadWrite))
        {
            var afterYear9999 = long.MaxValue;
            Assert.True(SetFileTime(handle, 0, 0, ref afterYear9999));
        }

        List<NewEntry> entries = [];
        List<ScanIssue> issues = [];
        new WindowsLister().List(_folder.Path, entries, issues, TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "c"], entries.Select(entry => entry.Name).Order());
        Assert.Equal((2, 0u), (entries[1].Size, entries[1].Modified));
        Assert.Equal((odd, IssueReason.ReadError), (Assert.Single(issues).Path, issues[0].Reason));
    }

    [DllImport("kernel32")]
    private static extern bool SetFileTime(SafeFileHandle file, nint created, nint accessed, ref long modified);
}
