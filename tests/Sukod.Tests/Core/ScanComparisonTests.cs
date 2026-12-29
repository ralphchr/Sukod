using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests;

public class ScanComparisonTests
{
    private static async Task<FileTree> Tree(Action<FakeDisk> fill)
    {
        var disk = new FakeDisk();
        fill(disk);
        return await disk.Scan();
    }

    private static string Size(int size) => new('x', size);

    private static ComparisonResult Compare(FileTree older, FileTree newer) =>
        ScanComparison.Compare(older, newer, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Lists_every_kind_of_change_biggest_first()
    {
        var older = await Tree(disk =>
        {
            disk.File("same", Size(9));
            disk.File("touched", Size(4));
            disk.File(@"a\grows", Size(10));
            disk.File(@"a\b\shrinks", Size(50));
            disk.File(@"old\one", Size(100));
            disk.File(@"old\two", Size(200));
            disk.File("was a file", Size(3));
        });
        var newer = await Tree(disk =>
        {
            disk.File("same", Size(9));
            disk.File("touched", Size(4), modified: 5000);
            disk.File(@"a\grows", Size(1010));
            disk.File(@"a\b\shrinks", Size(20));
            disk.File(@"new\one", Size(7));
            disk.File("empty", "");
            disk.File(@"was a file\now a folder", Size(2));
        });

        Assert.Equal(
            [
                new(@"a\grows", false, ChangeKind.Grown, 10, 1010),
                new("a", true, ChangeKind.Grown, 60, 1030),
                new("old", true, ChangeKind.Removed, 300, 0),
                new(@"a\b", true, ChangeKind.Shrunk, 50, 20),
                new(@"a\b\shrinks", false, ChangeKind.Shrunk, 50, 20),
                new("new", true, ChangeKind.Added, 0, 7),
                new("was a file", false, ChangeKind.Removed, 3, 0),
                new("was a file", true, ChangeKind.Added, 0, 2),
                new("empty", false, ChangeKind.Added, 0, 0),
            ],
            Compare(older, newer).Changes);
        Assert.Empty(Compare(older, newer).NotCompared);
        Assert.True(Compare(older, newer).IsTotalKnown);
        Assert.Empty(Compare(older, older).Changes);
    }

    [Fact]
    public async Task A_saved_scan_is_compared_with_what_is_on_the_disk_now()
    {
        using var folder = new TestFolder();
        folder.File("same", 10);
        folder.File(".grows", 20);
        folder.File(@"a\b\gone", 30, FileAttributes.Hidden | FileAttributes.System);
        folder.File(@"a\stays", 40);
        var cancel = TestContext.Current.CancellationToken;
        Task<ScanResult> Scan() => Scanner.ScanAsync(new ScanRequest(folder.Path, AccessMode.Standard, new WindowsLister()), null, cancel);
        using var saved = new MemoryStream();
        await SavedScans.SaveAsync(await Scan(), saved, cancel);

        folder.File(".grows", 25);
        File.SetAttributes(Path.Join(folder.Path, @"a\b\gone"), FileAttributes.Normal);
        File.Delete(Path.Join(folder.Path, @"a\b\gone"));
        folder.File(@"a\new", 100, FileAttributes.Hidden);

        saved.Position = 0;
        var result = Compare((await SavedScans.LoadAsync(saved, cancel)).Tree, (await Scan()).Tree);
        Assert.Equal(
            [
                new(@"a\new", false, ChangeKind.Added, 0, 100), new("a", true, ChangeKind.Grown, 70, 140),
                new(@"a\b", true, ChangeKind.Shrunk, 30, 0), new(@"a\b\gone", false, ChangeKind.Removed, 30, 0),
                new(".grows", false, ChangeKind.Grown, 20, 25),
            ],
            result.Changes);
        Assert.Empty(result.NotCompared);
    }

    [Fact]
    public void A_date_that_is_stored_differently_now_is_no_change()
    {
        // scans saved by an older version have 0 for files from before 1970
        static FileTree With(uint date)
        {
            var tree = new FileTree(@"X:\data");
            var folder = tree.AddChildren(FileTree.Root, [new("folder", 0, 0, date, EntryFlags.Folder)]);
            tree.AddChildren(folder, [new("empty", 0, 0, date, 0), new("file", 5, 5, date, 0)]);
            tree.Complete();
            return tree;
        }

        Assert.Empty(Compare(With(0), With(1)).Changes);
        Assert.Empty(Compare(With(1), With(0)).Changes);
    }

    [Fact]
    public async Task Deleted_entries_count_as_missing()
    {
        var older = await Tree(disk => disk.File(@"a\file", Size(5)));
        var newer = await Tree(disk => disk.File(@"a\file", Size(5)));
        newer.Remove(FakeDisk.Find(newer, @"a\file"));

        Assert.Equal(
            [new("a", true, ChangeKind.Shrunk, 5, 0), new(@"a\file", false, ChangeKind.Removed, 5, 0)], Compare(older, newer).Changes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Folders_with_unknown_content_are_listed_instead_of_compared(bool inOlder, bool inNewer)
    {
        void Fill(FakeDisk disk)
        {
            disk.File(@"users\me\file", Size(10));
            disk.File(@"users\private\file", Size(1000));
            disk.File(@"other\private\same", Size(1));
            disk.File(@"other\file", Size(5));
        }

        var older = await Tree(Fill);
        var newer = await Tree(disk =>
        {
            Fill(disk);
            disk.Lose(@"users\private\file");
            disk.File(@"users\me\file", Size(12));
            disk.File(@"other\file", Size(6));
        });
        foreach (var name in new[] { @"users\private", @"other\private" })
        {
            if (inOlder)
                older.AddFlags(FakeDisk.Find(older, name), EntryFlags.Unreadable);
            if (inNewer)
                newer.AddFlags(FakeDisk.Find(newer, name), EntryFlags.Unreadable);
        }

        var result = Compare(older, newer);

        Assert.Equal([@"other\private", @"users\private"], result.NotCompared);
        // "users" seems to have lost 998 bytes, but nobody knows; the unknown part of "other" is as big as before
        Assert.Equal([@"users\me", @"users\me\file", "other", @"other\file"], result.Changes.Select(change => change.Path));
        Assert.False(result.IsTotalKnown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Files_without_details_are_listed_instead_of_compared(bool inOlder)
    {
        var known = await Tree(disk =>
        {
            disk.File(@"a\unknown", Size(1000));
            disk.File(@"a\changes", "");
            disk.File(@"b\empty and unknown", "");
            disk.File(@"b\changes", "");
            disk.File(@"b\never known", "", modified: 0);
        });
        // this is what a lister reports when it can't read the details
        var partly = await Tree(disk =>
        {
            disk.File(@"a\unknown", "", modified: 0);
            disk.File(@"a\changes", Size(3));
            disk.File(@"b\empty and unknown", "", modified: 0);
            disk.File(@"b\changes", Size(4));
            disk.File(@"b\never known", "", modified: 0);
        });

        var result = inOlder ? Compare(partly, known) : Compare(known, partly);

        Assert.Equal([@"a\unknown", @"b\empty and unknown", @"b\never known"], result.NotCompared);
        // nobody knows what "a" gained or lost, while the unknown file in "b" makes no difference to its size
        Assert.Equal(["b", @"b\changes", @"a\changes"], result.Changes.Select(change => change.Path));
        Assert.False(result.IsTotalKnown);
    }

    [Fact]
    public async Task Unknown_folders_and_files_show_up_wherever_they_are()
    {
        var older = await Tree(disk =>
        {
            disk.File(@"old\deep\file");
            disk.File(@"old\denied", "", modified: 0);
        });
        var newer = await Tree(disk =>
        {
            disk.File(@"new\deep\file");
            disk.File(@"new\denied", "", modified: 0);
        });
        older.AddFlags(FakeDisk.Find(older, @"old\deep"), EntryFlags.Unreadable);
        newer.AddFlags(FakeDisk.Find(newer, @"new\deep"), EntryFlags.Unreadable);
        Assert.Equal([@"new\deep", @"new\denied", @"old\deep", @"old\denied"], Compare(older, newer).NotCompared);

        // the same unknown folder in both scans hides the same, as far as anybody knows
        Assert.True(Compare(older, older).IsTotalKnown);

        newer.AddFlags(FileTree.Root, EntryFlags.Unreadable);
        var result = Compare(older, newer);
        Assert.Equal(["", @"new\deep", @"new\denied", @"old\deep", @"old\denied"], result.NotCompared);
        Assert.Empty(result.Changes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Something_unreadable_may_be_of_any_kind(bool isOlderUnknown)
    {
        // Android sometimes gives neither the type nor the details of an entry
        var unknown = await Tree(disk =>
        {
            disk.File("a", Size(1));
            disk.Folder("thing");
        });
        unknown.AddFlags(FakeDisk.Find(unknown, "thing"), EntryFlags.Unreadable);
        var known = await Tree(disk =>
        {
            disk.File("a", Size(1));
            disk.File("thing", Size(5));
        });

        var result = isOlderUnknown ? Compare(unknown, known) : Compare(known, unknown);

        Assert.Empty(result.Changes);
        Assert.Equal(["thing"], result.NotCompared);
        Assert.False(result.IsTotalKnown);
    }

    [Fact]
    public async Task Files_that_a_stopped_scan_never_reached_are_not_missing()
    {
        async Task<FileTree> Stopped(string reached)
        {
            using var cancel = new CancellationTokenSource();
            var lister = new FakeLister((path, entries, _, token) =>
            {
                if (path == @"X:\")
                {
                    entries.AddRange([new("a", 0, 0, 0, EntryFlags.Folder), new("b", 0, 0, 0, EntryFlags.Folder)]);
                    return;
                }

                if (!path.EndsWith(reached))
                {
                    token.WaitHandle.WaitOne();
                    token.ThrowIfCancellationRequested();
                }

                entries.Add(new("file", 5, 5, 0, 0));
                cancel.CancelAfter(100);
            });
            return (await Scanner.ScanAsync(new ScanRequest(@"X:\", AccessMode.Standard, lister), null, cancel.Token)).Tree;
        }

        var result = Compare(await Stopped("a"), await Stopped("b"));

        Assert.Empty(result.Changes);
        Assert.Equal(["a", "b"], result.NotCompared);
    }

    [Fact]
    public async Task New_names_of_a_known_file_take_no_space()
    {
        var older = await Tree(disk => disk.File("a", Size(10), id: 1));
        var newer = await Tree(disk =>
        {
            disk.File("a", Size(10), id: 1);
            disk.File("b", Size(10), id: 1);
        });

        Assert.Equal([new ScanChange("b", false, ChangeKind.Added, 0, 0)], Compare(older, newer).Changes);
    }

    [Fact]
    public async Task Can_be_cancelled()
    {
        var tree = await Tree(disk => disk.File("a"));
        Assert.Throws<OperationCanceledException>(() => ScanComparison.Compare(tree, tree, new CancellationToken(true)));
    }
}
