using Avalonia.Headless.XUnit;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class CompareTests : IDisposable
{
    private const EntryFlags Folder = EntryFlags.Folder;

    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public CompareTests() => _shell = new Shell(_platform);

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public async Task Lists_changes_and_never_hides_what_is_unknown()
    {
        var older = Tree(@"S:\", [File("Pictures", 0, Folder), File("Closed", 0, Folder | EntryFlags.Unreadable), File("old.zip", 70), File("log.txt", 50)],
            [File("a.jpg", 1000), File("b.jpg", 3 << 20)]);
        var newer = Tree(@"s:\", [File("Pictures", 0, Folder), File("Closed", 0, Folder), File("new.bin", 0, date: 0), File("log.txt", 20)],
            [File("a.jpg", 5 << 20), File("b.jpg", 3 << 20)]);
        var page = await CompareAsync(older, newer);

        Assert.Equal(
            [
                @"Pictures, folder, larger, now 8.0 MB, +5.0 MB, s:\", @"a.jpg, file, larger, now 5.0 MB, +5.0 MB, s:\Pictures",
                @"old.zip, file, gone, −70 B, s:\", @"log.txt, file, smaller, now 20 B, −30 B, s:\", @"new.bin, file, new, unknown size, s:\",
            ],
            page.Rows.Select(row => row.Label));
        Assert.Equal(("5 changes, as far as both scans know", "5.0 MB larger than before, counting only what is known"), (page.Summary, page.DifferenceText));
        Assert.Contains("at least ", page.Older);
        Assert.StartsWith("2 items couldn't be compared", page.NotComparedText);
        page.ShowNotCompared();
        Assert.Equal([@"s:\Closed", @"s:\new.bin"], Assert.IsType<IssuesPage>(_shell.Page).Rows.Select(row => row.Path));
        _shell.Back();
        Assert.Same(page, _shell.Page);
        _shell.Back();
        Assert.Same(_shell.Start, _shell.Page);
    }

    [AvaloniaFact]
    public async Task Order_comes_from_the_dates_and_not_from_what_is_open()
    {
        var older = Tree(@"S:\", [File("Pictures", 0, Folder)], [File("a.jpg", 1000)]);
        var newer = Tree(@"S:\", [File("Pictures", 0, Folder)], []);
        var page = await CompareAsync(newer, older, openIsOlder: true);
        Assert.Equal(("2 changes", "1000 B smaller than before", false), (page.Summary, page.DifferenceText, page.HasNotCompared));
        Assert.Equal("gone", page.Rows.Single(row => row.Name == "a.jpg").KindText);

        page = await CompareAsync(older, older);
        Assert.Equal(("Nothing changed", "As large as before", 0), (page.Summary, page.DifferenceText, page.Rows.Count));
    }

    [AvaloniaFact]
    public async Task Another_place_or_a_damaged_file_is_explained()
    {
        await SaveAsync(Tree(@"M:\", [File("a", 1)], []), DateTimeOffset.Now);
        Assert.False(Assert.Single(_shell.Start.Saved).CanCompare);
        await _shell.Start.Saved[0].Compare();
        Assert.Null(_shell.Notice);

        _shell.Use(SamplePlatform.Scan(Tree(@"S:\", [File("a", 1)], [])));
        var page = _shell.Page;
        await _shell.Start.Saved[0].Compare();
        Assert.Contains(@"is a scan of M:\. Only scans of the same place can be compared, and S:\ is open.", _shell.Notice!.Text);

        await System.IO.File.WriteAllTextAsync(Directory.GetFiles(_platform.DataFolder, "*" + SavedScans.Extension, SearchOption.AllDirectories).Single(), "something else");
        await _shell.Start.Saved[0].Compare();
        Assert.EndsWith("is damaged or isn't a saved scan.", _shell.Notice!.Text);
        Assert.Same(page, _shell.Page);
    }

    [AvaloniaTheory]
    [InlineData(360, false)]
    [InlineData(360, true)]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    public async Task Result_can_be_read_on_every_screen(int width, bool dark)
    {
        const string name = "Family pictures and videos from the summer holidays, sorted by year";
        var older = Tree(@"S:\", [File(name, 0, Folder), File("Closed", 0, Folder | EntryFlags.Unreadable), File("backup.zip", 700L << 20)], [File("beach.mp4", 90L << 20)]);
        var newer = Tree(@"S:\", [File(name, 0, Folder), File("Closed", 0, Folder), File("notes.bin", 0, date: 0)], [File("beach.mp4", 90L << 20), File("sunset.mp4", 3L << 30)]);
        await SaveAsync(older, DateTimeOffset.Now.AddDays(-9));
        using var screen = new Screen(new MainView(_shell), width, 800, dark);
        _shell.Use(SamplePlatform.Scan(newer));
        _shell.Show(_shell.Start);
        await _shell.Start.RefreshAsync();
        var suffix = $"-{width}{(dark ? "-dark" : "")}";
        Check("compare-start");
        await _shell.Start.Saved[0].Compare();
        Check("compare");

        void Check(string shot)
        {
            screen.Capture(shot + suffix);
            screen.CheckText(shot + suffix);
            screen.CheckNames(shot + suffix);
        }
    }

    private static NewEntry File(string name, long size, EntryFlags flags = default, uint date = 1) => new(name, size, size, date, flags);

    /// <summary>The second list is the content of the first folder.</summary>
    private static FileTree Tree(string root, NewEntry[] top, NewEntry[] inside)
    {
        var tree = new FileTree(root);
        var first = tree.AddChildren(FileTree.Root, top);
        if (inside.Length > 0)
            tree.AddChildren(first, inside);
        tree.Complete();
        return tree;
    }

    private async Task<ComparePage> CompareAsync(FileTree saved, FileTree open, bool openIsOlder = false)
    {
        await SaveAsync(saved, DateTimeOffset.Now.AddDays(openIsOlder ? 1 : -1));
        _shell.Use(SamplePlatform.Scan(open));
        _shell.Show(_shell.Start);
        await _shell.Start.Saved[0].Compare();
        return Assert.IsType<ComparePage>(_shell.Page);
    }

    private async Task SaveAsync(FileTree tree, DateTimeOffset at)
    {
        await _shell.SavedScans.SaveAsync(SamplePlatform.Scan(tree, at), CancellationToken.None);
        await _shell.Start.RefreshAsync();
    }
}
