using Sukod.Core;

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

    private static IReadOnlyList<ScanChange> Compare(FileTree older, FileTree newer) =>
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
            Compare(older, newer));
        Assert.Empty(Compare(older, older));
    }

    [Fact]
    public async Task Deleted_entries_count_as_missing()
    {
        var older = await Tree(disk => disk.File(@"a\file", Size(5)));
        var newer = await Tree(disk => disk.File(@"a\file", Size(5)));
        newer.Remove(FakeDisk.Find(newer, @"a\file"));

        Assert.Equal(
            [new("a", true, ChangeKind.Shrunk, 5, 0), new(@"a\file", false, ChangeKind.Removed, 5, 0)], Compare(older, newer));
    }

    [Fact]
    public async Task Folders_that_only_one_scan_could_read_are_not_compared()
    {
        void Fill(FakeDisk disk)
        {
            disk.File(@"users\me\file", Size(10));
            disk.File(@"users\private\file", Size(1000));
            disk.File(@"both\private\file", Size(1));
        }

        var older = await Tree(Fill);
        var newer = await Tree(disk =>
        {
            Fill(disk);
            disk.Lose(@"users\private\file");
            disk.File(@"users\me\file", Size(12));
            disk.File(@"both\private\file", Size(2));
        });
        newer.AddFlags(FakeDisk.Find(newer, @"users\private"), EntryFlags.Unreadable);
        newer.AddFlags(FakeDisk.Find(newer, @"both\private"), EntryFlags.Unreadable);
        older.AddFlags(FakeDisk.Find(older, @"both\private"), EntryFlags.Unreadable);

        // the folder "users" seems to have lost 998 bytes, but nobody knows
        Assert.Equal(
            [@"users\me", @"users\me\file", "both", @"both\private", @"both\private\file"],
            Compare(older, newer).Select(change => change.Path));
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

        Assert.Equal([new ScanChange("b", false, ChangeKind.Added, 0, 0)], Compare(older, newer));
    }

    [Fact]
    public async Task Can_be_cancelled()
    {
        var tree = await Tree(disk => disk.File("a"));
        Assert.Throws<OperationCanceledException>(() => ScanComparison.Compare(tree, tree, new CancellationToken(true)));
    }
}
