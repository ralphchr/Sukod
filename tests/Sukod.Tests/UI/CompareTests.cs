using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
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
        Assert.Equal(("4 changes and the folders around them, as far as both scans know", "5.0 MB larger than before, counting only what is known"), (page.Summary, page.DifferenceText));
        Assert.Contains("at least ", page.Older);
        Assert.Equal(@"Sample, s:\", page.Place);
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
        Assert.Equal(("1 change and the folders around it", "1000 B smaller than before", false), (page.Summary, page.DifferenceText, page.HasNotCompared));
        Assert.Equal("", page.Warning);
        Assert.Equal("gone", page.Rows.Single(row => row.Name == "a.jpg").KindText);

        page = await CompareAsync(older, older);
        Assert.Equal(("Nothing changed", "As large as before", 0), (page.Summary, page.DifferenceText, page.Rows.Count));

        // a place without a name of its own
        Assert.Equal(@"S:\", (await CompareAsync(new OpenScan(SamplePlatform.Scan(newer).Result, @"S:\"))).Place);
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
        Assert.EndsWith("couldn't be compared. This is not a saved scan.", _shell.Notice!.Text);

        // the version comes after the eight bytes that identify the file
        await SaveAsync(Tree(@"S:\", [File("a", 1)], []), DateTimeOffset.Now.AddDays(1));
        var file = Directory.GetFiles(_platform.DataFolder, "*" + SavedScans.Extension, SearchOption.AllDirectories).MaxBy(System.IO.File.GetLastWriteTimeUtc)!;
        var bytes = await System.IO.File.ReadAllBytesAsync(file);
        bytes[8]++;
        await System.IO.File.WriteAllBytesAsync(file, bytes);
        await _shell.Start.Saved[0].Compare();
        Assert.EndsWith("couldn't be compared. This scan was saved by another version of Sukod.", _shell.Notice!.Text);
        await _shell.Start.Saved[0].Open();
        Assert.EndsWith("couldn't be opened. This scan was saved by another version of Sukod.", _shell.Notice!.Text);
        Assert.Same(page, _shell.Page);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Difference_is_not_known_when_only_one_scan_read_a_folder(bool cancelledFirst)
    {
        // a cancelled scan with 10 GB and a whole one with 100 GB are not 90 GB apart
        var part = Tree(@"S:\", [File("Not reached", 0, Folder | EntryFlags.Unreadable), File("a.bin", 10L << 30)], []);
        var whole = Tree(@"S:\", [File("Not reached", 0, Folder), File("a.bin", 10L << 30)], [File("b.bin", 90L << 30)]);
        await SaveAsync(cancelledFirst ? part : whole, DateTimeOffset.Now.AddDays(-1), cancelled: cancelledFirst);
        var page = await CompareAsync(SamplePlatform.Scan(cancelledFirst ? whole : part, cancelled: !cancelledFirst));

        Assert.Equal("The total difference isn't known, because the scans couldn't read the same things.", page.DifferenceText);
        Assert.Equal((0, "Nothing changed, as far as both scans know"), (page.Rows.Count, page.Summary));
        Assert.StartsWith("1 item couldn't be compared", page.NotComparedText);
        var (partText, wholeText) = cancelledFirst ? (page.Older, page.Newer) : (page.Newer, page.Older);
        Assert.EndsWith(": at least 10.0 GB, Full access, cancelled", partText);
        Assert.EndsWith(": 100.0 GB, Full access", wholeText);
    }

    [AvaloniaFact]
    public async Task Warns_when_the_scans_or_their_drives_differ()
    {
        await SaveAsync(Tree(@"E:\", [File("a", 1)], []), DateTimeOffset.Now.AddDays(-1), AccessMode.Standard, usage: new DriveUsage(1000, 500));
        var page = await CompareAsync(SamplePlatform.Scan(Tree(@"E:\", [File("a", 1)], []), usage: new DriveUsage(1000, 400)));
        Assert.Equal("The two scans had different access, so some changes can come from that.", page.Warning);
        page = await CompareAsync(SamplePlatform.Scan(Tree(@"E:\", [File("a", 1)], []), mode: AccessMode.Standard, usage: new DriveUsage(2000, 500)));
        Assert.Equal("The drive had another size then, so these can be two different drives.", page.Warning);
        // a folder has no size of a drive
        page = await CompareAsync(SamplePlatform.Scan(Tree(@"E:\", [File("a", 1)], []), mode: AccessMode.Standard));
        Assert.Equal("", page.Warning);
    }

    [AvaloniaFact]
    public async Task Files_deleted_with_the_app_are_explained()
    {
        FileTree Make() => Tree(@"S:\", [File("Pictures", 0, Folder)], [File("a.jpg", 1000), File("b.jpg", 500)]);
        // the saved scan is the newer one, and still found the file
        await SaveAsync(Make(), DateTimeOffset.Now.AddDays(1));
        var open = SamplePlatform.Scan(Make());
        open.Tree.Remove(2);
        var page = await CompareAsync(open);
        Assert.Equal("new", page.Rows.Single(row => row.Name == "a.jpg").KindText);
        Assert.StartsWith("Files were deleted with Sukod after the first scan.", page.Warning);

        // an older one says it is gone, which is right
        open = SamplePlatform.Scan(Make(), DateTimeOffset.Now.AddDays(2));
        open.Tree.Remove(2);
        page = await CompareAsync(open);
        Assert.Equal(("gone", ""), (page.Rows.Single(row => row.Name == "a.jpg").KindText, page.Warning));
        Assert.Equal("1 change and the folders around it", page.Summary);
    }

    [AvaloniaFact]
    public async Task Stopping_leaves_everything_as_it_was()
    {
        await SaveAsync(Tree(@"S:\", [File("a", 1)], []), DateTimeOffset.Now.AddDays(-1));
        _shell.Use(SamplePlatform.Scan(Tree(@"S:\", [File("a", 2)], [])));
        var page = _shell.Page;
        var gate = new TaskCompletionSource<Stream>();
        var comparing = _shell.Start.CompareAsync(() => gate.Task, "Old scan");
        Assert.Equal("Comparing with Old scan", _shell.Work!.Text);
        _shell.Work.Stop();
        gate.SetResult(System.IO.File.OpenRead(Directory.GetFiles(_platform.DataFolder, "*" + SavedScans.Extension, SearchOption.AllDirectories).Single()));
        await comparing;
        Assert.Equal((page, null, true), (_shell.Page, _shell.Notice, _shell.IsFree));
    }

    [AvaloniaFact]
    public async Task Thousands_of_changes_make_only_the_rows_on_screen()
    {
        const int Count = 50_000;
        await SaveAsync(Tree(@"S:\", [File("Pictures", 0, Folder)], []), DateTimeOffset.Now.AddDays(-1));
        using var screen = new Screen(new MainView(_shell), 360, 640);
        await CompareAsync(SamplePlatform.Scan(Tree(@"S:\", [File("Pictures", 0, Folder)], [.. Enumerable.Range(1, Count).Select(i => File($"Sample {i:00000}.jpg", i))])));
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        Assert.InRange(Rows().Count(), 1, 40);

        // to the last row with the keyboard, and the page scrolls along
        list.ContainerFromIndex(0)!.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        screen.Settle();
        screen.Capture();
        Assert.InRange(Rows().Count(), 1, 40);
        var last = Rows().MaxBy(list.IndexFromContainer)!;
        Assert.Equal(Count, list.IndexFromContainer(last));
        screen.CheckIsClear(last);

        // back up, row by row, never behind the bar at the top
        for (var i = 0; i < 12; i++)
        {
            screen.Window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            screen.Settle();
            screen.CheckIsClear((Control)screen.Window.FocusManager!.GetFocusedElement()!);
        }

        // and in pages: the first row that was hidden comes next
        list.ContainerFromIndex(Count - 12)!.Focus();
        var scroll = screen.Window.GetVisualDescendants().OfType<PageScroller>().Single();
        var before = scroll.Offset.Y;
        screen.Window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
        screen.Settle();
        Assert.InRange(before - scroll.Offset.Y, 300, 640 - 92 - 92);
        screen.Window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        screen.Settle();
        Assert.Equal(before, scroll.Offset.Y, 1.0);

        // a row that is pressed right above the page buttons stays under the pointer
        var selected = list.SelectedIndex;
        before = scroll.Offset.Y;
        screen.Window.MouseDown(new(315, 566), MouseButton.Left);
        screen.Settle();
        Assert.NotEqual(selected, list.SelectedIndex);
        Assert.Equal(before, scroll.Offset.Y);

        IEnumerable<ListBoxItem> Rows() => list.GetVisualDescendants().OfType<ListBoxItem>();
    }

    [AvaloniaTheory]
    [InlineData(360, 640, false)]
    [InlineData(360, 640, true)]
    [InlineData(800, 360, false)]
    [InlineData(1280, 800, false)]
    [InlineData(1280, 800, true)]
    public async Task Result_can_be_read_on_every_screen(int width, int height, bool dark)
    {
        const string name = "Family pictures and videos from the summer holidays, sorted by year";
        var older = Tree(@"S:\", [File(name, 0, Folder), File("Closed", 0, Folder | EntryFlags.Unreadable), File("backup.zip", 700L << 20)], [File("beach.mp4", 90L << 20)]);
        var newer = Tree(@"S:\", [File(name, 0, Folder), File("Closed", 0, Folder), File("notes.bin", 0, date: 0)], [File("beach.mp4", 90L << 20), File("sunset.mp4", 3L << 30)]);
        await SaveAsync(older, DateTimeOffset.Now.AddDays(-9), AccessMode.Standard);
        using var screen = new Screen(new MainView(_shell), width, height, dark);
        _shell.Use(SamplePlatform.Scan(newer));
        _shell.Show(_shell.Start);
        await _shell.Start.RefreshAsync();
        var suffix = $"-{width}{(dark ? "-dark" : "")}";
        Check("compare-start");
        screen.CheckRings("compare-start" + suffix);
        await _shell.Start.Saved[0].Compare();
        Check("compare");
        var scroll = screen.Window.GetVisualDescendants().OfType<CompareView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.ScrollToEnd();
        // the list only knows how long it is after its first rows are drawn
        screen.Window.UpdateLayout();
        scroll.ScrollToEnd();
        Check("compare-end");
        // the last row is above the floating page buttons
        var last = screen.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(item => item.DataContext is ChangeRow).Last();
        Assert.True(last.TranslatePoint(new Point(0, last.Bounds.Height), screen.Window)!.Value.Y < height - (width < 720 ? 76 : 0));
        screen.CheckRings("compare-end" + suffix);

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
        return await CompareAsync(SamplePlatform.Scan(open));
    }

    private async Task<ComparePage> CompareAsync(OpenScan open)
    {
        _shell.Use(open);
        _shell.Show(_shell.Start);
        await _shell.Start.Saved[0].Compare();
        return Assert.IsType<ComparePage>(_shell.Page);
    }

    private async Task SaveAsync(FileTree tree, DateTimeOffset at, AccessMode mode = AccessMode.Full, bool cancelled = false, DriveUsage? usage = null)
    {
        // two files saved within one tick of the clock have no newest one
        foreach (var earlier in Directory.GetFiles(_platform.DataFolder, "*" + SavedScans.Extension, SearchOption.AllDirectories))
            System.IO.File.SetLastWriteTimeUtc(earlier, DateTime.UtcNow.AddHours(-1));
        await _shell.SavedScans.SaveAsync(SamplePlatform.Scan(tree, at, mode, cancelled, usage), CancellationToken.None);
        await _shell.Start.RefreshAsync();
    }
}
