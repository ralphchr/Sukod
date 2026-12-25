using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class FoldersTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public FoldersTests() => _shell = new Shell(_platform);

    public void Dispose() => _platform.Dispose();

    private async Task<FoldersPage> ScanAsync()
    {
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var page = Assert.IsType<FoldersPage>(_shell.Tabs[2].Page);
        await page.Loaded;
        _shell.Show(page);
        return page;
    }

    private static TreeRow Row(FoldersPage page, string name) => page.Rows.Single(row => row.Name == name);

    [AvaloniaFact]
    public async Task Rows_are_sorted_by_size_and_open_in_place()
    {
        var page = await ScanAsync();
        Assert.Equal("Videos", page.Rows[0].Name);
        Assert.Equal(1, page.Rows.Sum(row => row.Share), 3);

        var before = page.Rows.Count;
        await page.OpenAsync(page.Rows[0]);
        Assert.All(page.Rows.Skip(1).Take(43), row => Assert.Equal(1, row.Depth));
        Assert.Equal(before + 43, page.Rows.Count);
        Assert.Equal(page.Rows.Skip(1).Take(43).OrderByDescending(row => page.Tree.Size(row.Index)).Select(row => row.Index),
            page.Rows.Skip(1).Take(43).Select(row => row.Index));

        await page.OpenAsync(page.Rows.First(row => row is { Depth: 1, CanOpen: true }));
        page.Close(page.Rows[0]);
        Assert.Equal(before, page.Rows.Count);
    }

    [AvaloniaFact]
    public async Task Special_rows_carry_their_badges_and_never_look_empty()
    {
        var page = await ScanAsync();

        Assert.Equal(["Protected"], Row(page, "pagefile.sys").Badges.Select(badge => badge.Text));
        Assert.Equal(["Hidden"], Row(page, ".cache").Badges.Select(badge => badge.Text));
        Assert.Equal(["System"], Row(page, "Windows").Badges.Select(badge => badge.Text));
        Assert.Equal(["Link"], Row(page, "Old profile").Badges.Select(badge => badge.Text));
        Assert.Equal("", Row(page, "Old profile").FilesText);
        Assert.Equal(["Hidden", "Incomplete"], Row(page, "Recovery").Badges.Select(badge => badge.Text));
        Assert.Equal(("unknown size", "", ""), (Row(page, "Recovery").SizeText, Row(page, "Recovery").ShareText, Row(page, "Recovery").OnDiskText));
        await page.OpenAsync(Row(page, "Cloud files"));
        Assert.Equal("Online only", page.Rows.First(row => row is { Depth: 1, CanOpen: false }).Badges.Single().Text);
    }

    [AvaloniaFact]
    public async Task Arrows_enter_and_backspace_move_through_the_tree()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();

        string Press(params PhysicalKey[] keys)
        {
            foreach (var key in keys)
            {
                screen.Window.KeyPressQwerty(key, RawInputModifiers.None);
                screen.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
                screen.Settle();
            }

            var focused = Assert.IsType<ListBoxItem>(TopLevel.GetTopLevel(list)!.FocusManager!.GetFocusedElement());
            Assert.Same(list.SelectedItem, focused.DataContext);
            return ((TreeRow)focused.DataContext!).Name;
        }

        // Tab reaches the list from anywhere before it
        for (var i = 0; i < 20 && !list.IsKeyboardFocusWithin; i++)
            screen.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.True(list.IsKeyboardFocusWithin);

        Assert.Equal("Videos", Press(PhysicalKey.ArrowDown, PhysicalKey.Home));
        Assert.Equal("Videos", Press(PhysicalKey.ArrowRight));
        Assert.True(page.Rows[0].IsOpen);
        Assert.Equal(page.Rows[1].Name, Press(PhysicalKey.ArrowRight));
        Assert.Equal(page.Rows[3].Name, Press(PhysicalKey.ArrowDown, PhysicalKey.ArrowDown));
        Assert.Equal("Videos", Press(PhysicalKey.Backspace));
        Assert.Equal("Videos", Press(PhysicalKey.ArrowLeft));
        Assert.False(page.Rows[0].IsOpen);
        Assert.Equal("Videos", Press(PhysicalKey.Enter));
        Assert.True(page.Rows[0].IsOpen);
        Assert.Equal(page.Rows[^1].Name, Press(PhysicalKey.End));
    }

    [AvaloniaFact]
    public async Task Place_is_kept_when_the_page_changes_and_moves_up_when_it_is_deleted()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var folder = page.Rows[0].Index;
        var part = page.Tree.Children(folder).First + 40;
        var file = page.Tree.Children(part).First;
        Assert.Equal((folder, part), (page.Tree.Parent(part), page.Tree.Parent(file)));

        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        _shell.Scan!.LookAt(part, file);
        _shell.Show(page);
        while (screen.Window.GetVisualDescendants().OfType<ListBox>().SingleOrDefault()?.SelectedItem is not TreeRow row || row.Index != file)
        {
            await Task.Delay(10);
            screen.Settle();
        }

        Assert.Equal((part, file), (_shell.Scan.Folder, _shell.Scan.Selected));
        // leaving with a selection must not clear the place
        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        Assert.Equal((part, file), (_shell.Scan.Folder, _shell.Scan.Selected));

        page.Tree.Remove(folder);
        _shell.Scan.ReportChange();
        Assert.Equal((FileTree.Root, null), (_shell.Scan.Folder, _shell.Scan.Selected));
    }

    [AvaloniaFact]
    public async Task A_million_entries_scroll_with_few_rows_alive()
    {
        const int Count = 1_000_000;
        var tree = new FileTree(@"S:\");
        var folder = tree.AddChildren(FileTree.Root, [new NewEntry("Many", 0, 0, 0, EntryFlags.Folder)]);
        tree.AddChildren(folder, Enumerable.Range(0, Count)
            .Select(i => new NewEntry($"Sample {i:0000000}.bin", i * 100L, i * 100L, 1, EntryFlags.None)).ToArray());
        tree.Complete();
        var scan = new OpenScan(new ScanResult
        {
            Tree = tree, Mode = AccessMode.Full, Issues = [], HasSizeOnDisk = true, FoundOnDisk = 0,
            StartedAt = DateTimeOffset.Now, Duration = TimeSpan.Zero,
        }, "Many files");
        _shell.Use(scan);
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();

        var clock = Stopwatch.StartNew();
        await page.OpenAsync(page.Rows[0]);
        screen.Settle();
        var opened = clock.Elapsed;
        Assert.Equal(Count + 1, page.Rows.Count);

        var slowest = TimeSpan.Zero;
        for (var step = 1; step <= 40; step++)
        {
            clock.Restart();
            // from single rows up to far jumps
            list.ScrollIntoView(step <= 20 ? step * 3 : step * 24_000);
            screen.Settle();
            slowest = clock.Elapsed > slowest ? clock.Elapsed : slowest;
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 60);
        }

        clock.Restart();
        page.Close(page.Rows[0]);
        screen.Settle();
        if (Environment.GetEnvironmentVariable("SUKOD_SHOTS") is { } shots)
            File.WriteAllText(Path.Combine(shots, "million.txt"), $"open {opened.TotalMilliseconds:0} ms, slowest scroll step {slowest.TotalMilliseconds:0} ms, close {clock.ElapsedMilliseconds} ms");
        Assert.True(opened < TimeSpan.FromSeconds(10) && slowest < TimeSpan.FromSeconds(1), $"open {opened}, slowest step {slowest}");
    }
}
