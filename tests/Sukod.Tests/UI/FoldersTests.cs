using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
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
    public async Task Unknown_sizes_are_marked_up_the_whole_path()
    {
        var tree = new FileTree(@"S:\");
        var top = tree.AddChildren(FileTree.Root, [File("Outer", 0, EntryFlags.Folder), File("Whole", 0, EntryFlags.Folder), File("Phone", 0, EntryFlags.Folder)]);
        tree.AddChildren(top + 1, [File("a.bin", 5 << 20)]);
        var middle = tree.AddChildren(top, [File("Middle", 0, EntryFlags.Folder), File("b.bin", 3 << 20)]);
        tree.AddChildren(middle, [File("Closed", 0, EntryFlags.Folder | EntryFlags.Unreadable)]);
        // no size and no date: the details couldn't be read
        tree.AddChildren(top + 2, [new NewEntry("c.bin", 0, 0, 0, EntryFlags.None), File("empty.txt", 0)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        foreach (var name in new[] { "Outer", "Middle", "Phone" })
            await page.OpenAsync(Row(page, name));

        Assert.Equal(["Outer: at least 3.0 MB", "Middle: unknown size", "Closed: unknown size", "Phone: unknown size", "c.bin: unknown size"],
            from name in new[] { "Outer", "Middle", "Closed", "Phone", "c.bin" } select $"{name}: {Row(page, name).SizeText}");
        Assert.Equal(5, page.Rows.Count(row => row.Badges.Any(badge => badge.Text == "Incomplete")));
        Assert.Equal(("at least 3.0 MB", ""), (Row(page, "Outer").OnDiskText, Row(page, "Middle").OnDiskText));
        Assert.Equal(("5.0 MB", "0 B"), (Row(page, "Whole").SizeText, Row(page, "empty.txt").SizeText));
        Assert.Equal("At least 8.0 MB in 4 files", page.Summary);
        var overview = (OverviewPage)_shell.Tabs[1].Page;
        await overview.Loaded;
        Assert.Equal(["5.0 MB", "at least 3.0 MB"], overview.LargestFolders.Take(2).Select(row => row.SizeText));
        Assert.True(overview.HasPartialFolders);

        static NewEntry File(string name, long size, EntryFlags flags = default) => new(name, size, size, 1, flags);
    }

    [AvaloniaFact]
    public async Task Huge_folder_opened_twice_while_loading_has_its_rows_once()
    {
        var page = ShowMany(6000);
        await page.Loaded;
        var row = page.Rows[0];

        var first = page.OpenAsync(row);
        page.Close(row);
        var second = page.OpenAsync(row);
        await Task.WhenAll(first, second);

        Assert.Equal(6001, page.Rows.Count);
        page.Close(row);
        Assert.Single(page.Rows);
    }

    [AvaloniaFact]
    public async Task Double_click_opens_a_row_and_twice_on_the_arrow_closes_it_again()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var row = screen.Window.GetVisualDescendants().OfType<ListBox>().Single().GetVisualDescendants().OfType<ListBoxItem>().First();
        var arrow = row.GetVisualDescendants().OfType<Button>().First();

        DoubleClick(arrow, 0.5);
        Assert.Equal((false, "Open Videos"), (page.Rows[0].IsOpen, AutomationProperties.GetName(arrow)));
        DoubleClick(row, 0.3);
        Assert.Equal((true, "Close Videos"), (page.Rows[0].IsOpen, AutomationProperties.GetName(arrow)));

        void DoubleClick(Control control, double across)
        {
            var at = screen.PointIn(control, across);
            for (var i = 0; i < 2; i++)
            {
                screen.Window.MouseDown(at, MouseButton.Left);
                screen.Window.MouseUp(at, MouseButton.Left);
            }

            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Button_counts_only_what_is_still_marked()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        list.Selection.SelectRange(0, 2);
        Assert.Equal("Delete 3 items", page.DeleteText);

        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        page.Tree.Remove(page.Rows[0].Index);
        _shell.Scan!.LookAt(FileTree.Root);
        _shell.Scan.ReportChange();
        _shell.Show(page);
        screen.Settle();
        Assert.Equal((false, "Delete"), (page.HasSelection, page.DeleteText));

        // the same while the page is on screen
        list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        list.Selection.SelectRange(0, 1);
        Assert.Equal("Delete 2 items", page.DeleteText);
        page.Tree.Remove(page.Rows[0].Index);
        page.Tree.Remove(page.Rows[1].Index);
        _shell.Scan.ReportChange();
        screen.Settle();
        Assert.Equal((false, "Delete"), (page.HasSelection, page.DeleteText));
    }

    [AvaloniaFact]
    public async Task Headings_end_where_their_numbers_end()
    {
        await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var cells = screen.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("cell") && text.IsEffectivelyVisible)
            .Select(text => Math.Round(text.TranslatePoint(new Point(text.Bounds.Width, 0), screen.Window)!.Value.X)).ToList();
        Assert.True(cells.Count > 9);
        Assert.Equal(3, cells.Distinct().Count());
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
        await Wait.UntilAsync(() =>
        {
            screen.Settle();
            return Focused(screen)?.Index == file;
        });
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Empty(list.Selection.SelectedIndexes);
        Assert.Equal((part, file), (_shell.Scan.Folder, _shell.Scan.Selected));
        list.SelectedItem = Focused(screen);
        // leaving with a selection must not clear the place
        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        Assert.Equal((part, file), (_shell.Scan.Folder, _shell.Scan.Selected));

        page.Tree.Remove(folder);
        _shell.Scan.ReportChange();
        Assert.Equal((FileTree.Root, null), (_shell.Scan.Folder, _shell.Scan.Selected));
    }

    [AvaloniaFact]
    public async Task List_map_and_ring_show_the_same_place()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        var videos = page.Rows[0].Index;
        list.SelectedIndex = 0;
        Assert.True(page.CanDelete);

        page.View = FolderView.Map;
        var map = await ChartAsync<TreemapView>(screen);
        Assert.Equal((FileTree.Root, videos, false, true), (map.Folder, map.Selected, page.CanGoUp, page.CanDelete));
        Assert.False(list.IsEffectivelyVisible);
        // Enter opens the marked folder
        map.GetVisualDescendants().OfType<ChartItem>().Single(item => !item.IsGroup && item.Index == videos).Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await ChartAsync<TreemapView>(screen);
        Assert.Equal((videos, null, @"S:\Videos", true), (_shell.Scan!.Folder, _shell.Scan.Selected, page.Place, page.CanGoUp));

        page.View = FolderView.Ring;
        var ring = await ChartAsync<PieChart>(screen);
        Assert.Equal((videos, null), (ring.Folder, ring.Selected));

        // the list shows what is inside as well, and ticks nothing that the user didn't tick
        page.View = FolderView.List;
        screen.Settle();
        Assert.Equal((null, true, page.Rows[0]), (list.SelectedItem, page.Rows[0].IsOpen, Focused(screen)));
        Assert.Empty(screen.Window.GetVisualDescendants().OfType<EntryChart>());

        page.View = FolderView.Ring;
        ring = await ChartAsync<PieChart>(screen);
        Assert.Equal(videos, ring.Folder);
        var up = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Up" });
        up.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await ChartAsync<PieChart>(screen);
        Assert.Equal((FileTree.Root, videos, false), (_shell.Scan.Folder, _shell.Scan.Selected, up.IsEnabled));

        // marked, not opened, although its row is open in the list
        page.View = FolderView.List;
        screen.Settle();
        Assert.Equal((null, page.Rows[0]), (list.SelectedItem, Focused(screen)));
        Assert.Equal((FileTree.Root, videos), (_shell.Scan.Folder, _shell.Scan.Selected));

        // whoever uses the keys stays on the switch, and Tab leads to the place
        var tabs = screen.Window.GetVisualDescendants().OfType<PageTabs>().Single(tabs => Equals(tabs.SelectedItem, FolderView.List));
        page.LookAt(FileTree.Root, page.Rows.Last(row => row.Depth == 0).Index);
        page.View = FolderView.Map;
        await ChartAsync<TreemapView>(screen);
        tabs.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
        page.View = FolderView.List;
        screen.Settle();
        Assert.True(tabs.IsKeyboardFocusWithin);
        for (var i = 0; i < 3 && !list.IsKeyboardFocusWithin; i++)
            Press(screen, PhysicalKey.Tab);
        Assert.Same(page.Rows.Last(row => row.Depth == 0), Focused(screen));
        Assert.Null(list.SelectedItem);
    }

    [AvaloniaFact]
    public async Task Hidden_list_never_moves_the_picture_and_forgets_its_marks()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        var (first, second) = (page.Rows[1], page.Rows[0]);
        await page.OpenAsync(second);
        screen.Settle();
        var inside = page.Rows[1];
        Assert.Equal(1, inside.Depth);
        list.Selection.Select(page.Rows.IndexOf(first));
        list.Selection.Select(1);
        page.LookAt(inside);
        Assert.Equal((second.Index, inside.Index), (_shell.Scan!.Folder, _shell.Scan.Selected));

        page.View = FolderView.Map;
        var map = await ChartAsync<TreemapView>(screen);
        // part of the folder is gone, and with it a row that was marked in the list
        page.Tree.Remove(inside.Index);
        _shell.Scan.ReportChange();
        await ChartAsync<TreemapView>(screen);
        Assert.Equal((second.Index, second.Index, @"S:\" + second.Name, true), (map.Folder, _shell.Scan.Folder, page.Place, page.CanGoUp));

        // at the top with nothing marked, so the list has no row to go to
        Assert.True(_shell.Back());
        page.LookAt(FileTree.Root);
        await ChartAsync<TreemapView>(screen);
        page.View = FolderView.List;
        screen.Settle();
        Assert.Equal((0, 0, "Delete"), (list.Selection.Count, page.SelectedCount, page.DeleteText));

        page.View = FolderView.Map;
        list.SelectedIndex = 0;
        Assert.Equal((FileTree.Root, null), (_shell.Scan.Folder, _shell.Scan.Selected));
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map)]
    [InlineData(FolderView.Ring)]
    public async Task Button_to_the_folder_above_hands_the_focus_to_where_the_user_was(FolderView view)
    {
        var page = await ScanAsync();
        var videos = page.Rows[0].Index;
        page.LookAt(videos);
        page.View = view;
        using var screen = new Screen(new MainView(_shell), 360, 700);
        await ChartAsync<EntryChart>(screen);
        screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Up" }).Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await ChartAsync<EntryChart>(screen);
        screen.Capture($"folders-{view.ToString().ToLowerInvariant()}-place");
        Assert.Equal(videos, Assert.IsAssignableFrom<ChartItem>(screen.Window.FocusManager!.GetFocusedElement()).Index);
    }

    [AvaloniaTheory]
    [InlineData(360, 700)]
    [InlineData(720, 700)]
    [InlineData(1280, 820)]
    public async Task Delete_button_names_a_single_entry_where_there_is_room(int width, int height)
    {
        var tree = new FileTree(@"S:\");
        var names = new[] { "Holiday 2024", "Interview with the whole team, second recording (final cut).mp4", "Notes.txt" };
        tree.AddChildren(FileTree.Root, names.Select((name, i) => new NewEntry(name, 9 - i, 9 - i, 1, i == 0 ? EntryFlags.Folder : EntryFlags.None)).ToArray());
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        var delete = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Delete");
        foreach (var name in names)
        {
            list.SelectedItem = page.Rows.Single(row => row.Name == name);
            screen.Capture(name == names[1] ? $"folders-delete-name-{width}" : null);
            var text = delete.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible);
            var shown = string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));
            Assert.Equal(width < 720 ? "Delete 1" : name == names[1] ? "Delete Interview w…" : $"Delete {name}", shown[..Math.Min(shown.Length, 19)]);
            if (width >= 720)
                Assert.EndsWith(name[^8..], shown);
            // a screen reader says all of it
            Assert.Equal($"Delete {name}", AutomationProperties.GetName(delete));
            Assert.True(delete.TranslatePoint(new Point(delete.Bounds.Width, 0), screen.Window)!.Value.X <= width - 16);
        }

        list.SelectAll();
        Assert.Equal("Delete 3 items", page.DeleteText);
    }

    [AvaloniaTheory]
    [InlineData(360)]
    [InlineData(1280)]
    public async Task Size_of_the_mark_is_visible_next_to_any_name(int width)
    {
        var tree = new FileTree(@"S:\");
        tree.AddChildren(FileTree.Root, [new(string.Concat(Enumerable.Repeat("Sample name ", 21)) + ".mp4", 5 << 20, 5 << 20, 1, EntryFlags.None), new("b.txt", 1 << 20, 1 << 20, 1, EntryFlags.None)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        page.View = FolderView.Map;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), width, 700);
        await MarkAsync(screen, 1);
        screen.Capture($"folders-map-{width}-long");
        var size = screen.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text is { Name: "MarkedSize" });
        Assert.Equal("5.0 MB", size.Text);
        var right = size.TranslatePoint(new Point(size.Bounds.Width, 0), screen.Window)!.Value.X;
        Assert.True(size.Bounds.Width >= size.DesiredSize.Width && size.Bounds.Width > 30 && right <= width - 16, $"The size ends at {right}.");
    }

    [AvaloniaFact]
    public async Task Back_leaves_one_folder_of_a_picture_after_the_other()
    {
        var page = await ScanAsync();
        var videos = page.Rows[0].Index;
        var part = page.Tree.Children(videos).First + 40;
        page.LookAt(part);
        page.View = FolderView.Map;
        using var screen = new Screen(new MainView(_shell), 412, 915);
        var map = await ChartAsync<TreemapView>(screen);
        Assert.Equal(part, map.Folder);

        Assert.True(_shell.Back());
        await ChartAsync<TreemapView>(screen);
        Assert.Equal((videos, part, null), (map.Folder, map.Place, page.Marked));
        Assert.True(_shell.Back());
        await ChartAsync<TreemapView>(screen);
        Assert.Equal((FileTree.Root, videos, null), (map.Folder, map.Place, page.Marked));
        Assert.True(_shell.Back());
        Assert.Same(_shell.Start, _shell.Page);

        // the list has no folder to leave
        page.LookAt(videos);
        page.View = FolderView.List;
        _shell.Show(page);
        Assert.True(_shell.Back());
        Assert.Same(_shell.Start, _shell.Page);
    }

    [AvaloniaFact]
    public async Task Picture_leaves_a_deleted_folder_and_stays_when_the_phone_is_turned()
    {
        var page = await ScanAsync();
        var folder = page.Rows[0].Index;
        page.View = FolderView.Map;
        page.LookAt(folder);
        using (var before = new Screen(new MainView(_shell), 412, 915))
            Assert.Equal(folder, (await ChartAsync<TreemapView>(before)).Folder);

        using var screen = new Screen(new MainView(_shell), 915, 412);
        var map = await ChartAsync<TreemapView>(screen);
        Assert.Equal((FolderView.Map, folder), (page.View, map.Folder));
        page.Tree.Remove(folder);
        _shell.Scan!.ReportChange();
        await ChartAsync<TreemapView>(screen);
        Assert.Equal((FileTree.Root, FileTree.Root, false), (map.Folder, _shell.Scan.Folder, page.CanGoUp));
        Assert.DoesNotContain(map.GetVisualDescendants().OfType<ChartItem>(), item => item.Index == folder);

        // a picture can be too small for one file
        var file = Enumerable.Range(1, page.Tree.Count - 1).First(index => page.Tree.Name(index) == "Readme.txt");
        _shell.Search!.Files.ShowInFolders(new FileRow(_shell.Scan, file));
        Assert.True(page.IsList);
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map, 360, false)]
    [InlineData(FolderView.Map, 360, true)]
    [InlineData(FolderView.Map, 1280, false)]
    [InlineData(FolderView.Map, 1280, true)]
    [InlineData(FolderView.Ring, 360, false)]
    [InlineData(FolderView.Ring, 360, true)]
    [InlineData(FolderView.Ring, 1280, false)]
    [InlineData(FolderView.Ring, 1280, true)]
    [InlineData(FolderView.Map, 760, false)]
    [InlineData(FolderView.Ring, 760, false)]
    public async Task Pictures_fit_on_every_screen(FolderView view, int width, bool dark)
    {
        var page = await ScanAsync();
        page.View = view;
        using var screen = new Screen(new MainView(_shell), width, width switch { 360 => 700, 760 => 360, _ => 820 }, dark);
        await Check("");
        page.LookAt(page.Rows[0].Index);
        page.View = FolderView.List;
        screen.Settle();
        page.SelectedCount = 12_345;
        screen.Capture($"folders-actions-{width}");
        screen.CheckFits("actions");
        page.View = FolderView.List;
        page.View = view;
        page.LookAt(page.Rows[0].Index);
        await MarkAsync(screen, page.Rows[2].Index);
        await Check("-inside");
        Assert.Equal(("Marked: Videos part 1", page.Scan.SizeText(page.Marked!.Value)), (page.MarkedText, page.MarkedSize));
        Assert.All([page.MarkedText, page.MarkedSize], shown => Assert.Contains(screen.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == shown));
        Assert.Equal(("Delete Videos part 1", "Delete 1"), (page.DeleteText, page.ShortDeleteText));
        // an edge says that there is more below, and goes away at the end
        var picture = screen.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Picture");
        var more = screen.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "More");
        Assert.Equal(width != 1280, more.IsVisible);
        picture.ScrollToEnd();
        await Check("-end");
        Assert.False(more.IsVisible);

        async Task Check(string place)
        {
            await ChartAsync<EntryChart>(screen);
            var name = $"folders-{view.ToString().ToLowerInvariant()}-{width}{place}{(dark ? "-dark" : "")}";
            screen.Capture(name);
            screen.CheckFits("bar", "actions");
            screen.CheckNames(name);
            screen.CheckRings(name);
            // text that is leaving the screen may be pale
            var edge = screen.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "More");
            edge.Opacity = 0;
            screen.CheckText(name);
            edge.Opacity = 1;
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    [InlineData(412, false)]
    [InlineData(412, true)]
    public async Task Lines_lead_into_open_folders_and_marks_are_easy_to_see(int width, bool dark)
    {
        const long GB = 1L << 30;
        var tree = new FileTree(@"S:\");
        var users = tree.AddChildren(FileTree.Root, [Folder("Users"), Folder("Programs"), new("pagefile.sys", 9 * GB, 9 * GB, 1, EntryFlags.Protected)]);
        tree.AddChildren(users + 1, [new("Editor.exe", 30 * GB, 30 * GB, 1, 0)]);
        var sam = tree.AddChildren(users, [Folder("Sam"), new("Shared notes.txt", GB / 5, GB / 5, 1, 0)]);
        var data = tree.AddChildren(sam, [Folder("AppData", EntryFlags.Hidden), new("Holiday.mp4", 21 * GB, 21 * GB, 1, 0)]);
        var local = tree.AddChildren(data, [Folder("Local"), Folder("Roaming")]);
        tree.AddChildren(local + 1, [new("Mail.db", 12 * GB, 12 * GB, 1, 0)]);
        var apps = tree.AddChildren(local, [Folder("Packages"), Folder("Photo editor"), Folder("Temp"), new("Icons.cache", GB, GB, 1, 0)]);
        for (var i = 0; i < 3; i++)
            tree.AddChildren(apps + i, [new("Data.bin", (22 - 6 * i) * GB, (22 - 6 * i) * GB, 1, 0)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        string[] open = ["Users", "Sam", "AppData", "Local", "Photo editor"];
        foreach (var name in open)
            await page.OpenAsync(Row(page, name));
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), width, 820, dark);
        screen.Window.FocusManager!.Focus(null);
        var shot = $"folders-tree-{width}{(dark ? "-dark" : "")}";
        // the first one can still show the page on its way in
        screen.Capture();
        var pixels = screen.Capture(shot);
        screen.CheckText(shot);

        // every branch has its own colour, and never the one of the branch around it
        Assert.Equal(["Branch0", "Branch1", "Branch2", "Branch3", "Branch1"], open.Select(name => Row(page, name).Colour));
        Assert.Null(Row(page, "Packages").Colour);

        // the last ones can be under the fade
        var rows = screen.Window.GetVisualDescendants().OfType<TreeLines>().Where(row => row.IsEffectivelyVisible).Take(8).ToList();
        foreach (var row in rows)
        {
            // one line for each open folder around it, right below the arrow of that folder, and nothing between two lines
            var depth = ((TreeRow)row.DataContext!).Depth;
            var card = At(row, row.Bounds.Width - 10);
            for (var level = 1; level <= depth; level++)
            {
                Assert.True(Contrast.Between(At(row, row.ArrowMiddle - level * row.Step), card) > 1.3);
                Assert.Equal(card, At(row, row.ArrowMiddle - (level - 0.5) * row.Step));
            }
        }

        // the colour of a marked row starts where the row starts, and not at the edge of the list
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single(part => part.IsEffectivelyVisible);
        list.SelectedIndex = 3;
        pixels = screen.Capture(shot + "-marked");
        screen.CheckText(shot + "-marked");
        Assert.NotEqual(At(rows[1], rows[1].Bounds.Width - 10), At(rows[3], rows[3].Bounds.Width - 10));
        Assert.Equal(At(rows[1], rows[1].Bounds.Width - 10), At(rows[3], -4));

        page.Close(page.Rows[0]);
        screen.Capture();
        Assert.All(screen.Window.GetVisualDescendants().OfType<TreeLines>().Where(row => row.IsEffectivelyVisible), row => Assert.Equal(0, row.Indent.Left));

        static NewEntry Folder(string name, EntryFlags flags = 0) => new(name, 0, 0, 1, EntryFlags.Folder | flags);
        Color At(TreeLines row, double x) => row.TranslatePoint(new Point(x, 4), screen.Window)!.Value is var place ? pixels[(int)place.X, (int)place.Y] : default;
    }

    [AvaloniaFact]
    public async Task Boxes_mark_several_rows_and_the_row_itself_marks_only_one()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single(part => part.IsEffectivelyVisible);
        list.Selection.Clear();

        foreach (var index in new[] { 1, 3, 4 })
            ClickBox(index);
        screen.Capture("folders-boxes");
        Assert.Equal([1, 3, 4], list.Selection.SelectedIndexes);
        Assert.Equal(3, page.SelectedCount);
        ClickBox(3);
        Assert.Equal([1, 4], list.Selection.SelectedIndexes);

        // the rows on screen show other entries after a jump, and none of them may take the tick along
        await page.OpenAsync(page.Rows[0]);
        screen.Settle();
        Assert.True(page.Rows.Count > 40);
        int[] ticked = [.. list.Selection.SelectedIndexes];
        for (var round = 0; round < 3; round++)
        {
            foreach (var index in new[] { page.Rows.Count - 1, page.Rows.Count / 2, 0 })
            {
                list.ScrollIntoView(index);
                screen.Settle();
                Assert.Equal(ticked, list.Selection.SelectedIndexes);
                foreach (var row in list.GetRealizedContainers().Cast<ListBoxItem>())
                {
                    var isTicked = ticked.Contains(list.IndexFromContainer(row));
                    Assert.Equal((isTicked, isTicked), (row.IsSelected, row.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked == true));
                }
            }
        }

        page.Close(page.Rows[0]);
        screen.Settle();
        Assert.Equal([1, 4], list.Selection.SelectedIndexes);

        Click(screen.PointIn(Row(2), 0.4));
        Assert.Equal([2], list.Selection.SelectedIndexes);
        ClickBox(2);
        Assert.Empty(list.Selection.SelectedIndexes);
        Assert.False(page.HasSelection);

        // the folder that was open in the map is not one of the marked ones
        page.View = FolderView.Map;
        page.LookAt(page.Rows[1].Index);
        await ChartAsync<TreemapView>(screen);
        page.View = FolderView.List;
        screen.Settle();
        ClickBox(0);
        Assert.Equal([0], list.Selection.SelectedIndexes);
        Assert.Equal($"Delete {page.Rows[0].Name}", page.DeleteText);

        // a finger that rests on a box marks the row, and leaves it marked when it goes
        var place = screen.PointIn(Row(0).GetVisualDescendants().OfType<CheckBox>().Single());
        var finger = screen.Window.TouchBegin(place);
        await Wait.UntilAsync(() => list.IsMarking);
        screen.Window.TouchEnd(finger, place);
        screen.Settle();
        Assert.Equal([0], list.Selection.SelectedIndexes);

        Control Row(int index) => list.ContainerFromIndex(index)!;

        void ClickBox(int index)
        {
            // the box is there as soon as the pointer is
            screen.Window.MouseMove(screen.PointIn(Row(index), 0.4));
            screen.Settle();
            Click(screen.PointIn(Row(index).GetVisualDescendants().OfType<CheckBox>().Single(box => box.IsEffectivelyVisible)));
        }

        void Click(Point at)
        {
            screen.Window.MouseDown(at, MouseButton.Left);
            screen.Window.MouseUp(at, MouseButton.Left);
            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Shift_marks_from_the_right_row_whatever_opens_or_closes()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single(part => part.IsEffectivelyVisible);
        var (first, second) = (page.Rows[0], page.Rows[1]);

        // from the place that is shown, not from the first row or from an older mark
        await ShowAsync(page.Rows[5]);
        ShiftClick(7);
        Assert.Equal([5, 6, 7], list.Selection.SelectedIndexes);
        await ShowAsync(page.Rows[5]);
        screen.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        screen.Settle();
        Assert.Equal([5, 6], list.Selection.SelectedIndexes);

        // a folder above it opens and closes again, and the list stays where the user is
        await ShowAsync(page.Rows[5]);
        await page.OpenAsync(first);
        screen.Settle();
        var count = page.Rows.Count(row => row.Depth > 0);
        Assert.True(count > 20);
        ShiftClick(count + 7);
        Assert.Equal([count + 5, count + 6, count + 7], list.Selection.SelectedIndexes);
        await ShowAsync(page.Rows[count + 5]);
        list.ScrollIntoView(0);
        screen.Settle();
        page.Close(first);
        screen.Settle();
        Assert.Equal(0, list.Scroll!.Offset.Y);
        ShiftClick(7);
        Assert.Equal([5, 6, 7], list.Selection.SelectedIndexes);

        // rows that come between two marked ones, or between the start and a marked one
        foreach (var start in new[] { 8, 0 })
        {
            list.Selection.Clear();
            list.Selection.Select(8 - start);
            list.Selection.Select(start);
            Assert.Equal(start, list.Selection.AnchorIndex);
            await page.OpenAsync(second);
            screen.Settle();
            var added = page.Rows.Count(row => row.Depth > 0);
            Assert.True(added > 5);
            Assert.Equal(start == 0 ? 0 : start + added, list.Selection.AnchorIndex);
            page.Close(second);
            screen.Settle();
        }

        list.Selection.Clear();
        list.Selection.Select(8);
        list.Selection.AnchorIndex = 0;
        await page.OpenAsync(second);
        Assert.Equal(0, list.Selection.AnchorIndex);
        page.Close(second);

        // the folder around the place closes
        await page.OpenAsync(first);
        await ShowAsync(page.Rows[4]);
        page.Close(first);
        screen.Settle();
        ShiftClick(7);
        Assert.Equal([7], list.Selection.SelectedIndexes);

        // the rows stay with the page, and must not keep a list that is gone
        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        Assert.Null(list.ItemsSource);

        async Task ShowAsync(TreeRow row)
        {
            list.SelectedIndex = page.Rows.Count - 1;
            page.View = FolderView.Map;
            page.LookAt(row);
            await ChartAsync<TreemapView>(screen);
            page.View = FolderView.List;
            screen.Settle();
            Assert.Equal((0, row), (list.Selection.Count, Focused(screen)));
        }

        void ShiftClick(int index)
        {
            list.ScrollIntoView(index);
            screen.Settle();
            var at = screen.PointIn(list.ContainerFromIndex(index)!, 0.4);
            screen.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
            screen.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
            screen.Settle();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Names_get_all_the_free_room_on_a_phone(bool dark)
    {
        string[] folders = ["Family videos", "Summer 2024", "Camera part 1", "Second week", "Raw files"];
        var tree = new FileTree(@"S:\");
        var parent = FileTree.Root;
        for (var i = 0; i < folders.Length; i++)
        {
            var first = tree.AddChildren(parent, [new(folders[i], 0, 0, 1, EntryFlags.Folder),
                new($"Holiday video part {i + 1} 012.mp4", (900L - i) << 20, (900L - i) << 20, 1, i == 2 ? EntryFlags.Hidden : 0), new("Notes.txt", 5000, 5000, 1, 0)]);
            parent = first;
        }

        tree.AddChildren(parent, [new("Holiday video part 6 012.mp4", 1000L << 20, 1000L << 20, 1, 0),
            new("Closed", 0, 0, 1, EntryFlags.Folder | EntryFlags.Unreadable)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        foreach (var name in folders)
            await page.OpenAsync(Row(page, name));
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 360, 800, dark);
        screen.Capture("folders-deep-360" + (dark ? "-dark" : ""));
        screen.CheckText("deep");

        var rows = screen.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.DataContext is TreeRow).ToList();
        Assert.Contains(rows, row => ((TreeRow)row.DataContext!).Depth == 5);
        foreach (var row in rows)
        {
            var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
            var (name, size) = (texts.Single(text => text.Classes.Contains("name")), texts.First(text => text.Classes.Contains("size")));
            Assert.DoesNotContain(name.TextLayout.TextLines, line => line.HasCollapsed);
            var room = ((Control)name.Parent!).TranslatePoint(new Point(((Control)name.Parent!).Bounds.Width, 0), screen.Window)!.Value.X;
            var next = size.TranslatePoint(new Point(size.Bounds.Width - size.TextLayout.Width, 0), screen.Window)!.Value.X;
            Assert.InRange(next - room, 8, 60);
        }
    }

    [AvaloniaFact]
    public async Task Long_press_marks_several_rows_by_touch()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();

        // a tap marks one row, as with a mouse
        Tap(0);
        Tap(1);
        Assert.Equal((1, false), (page.SelectedCount, list.IsMarking));

        await HoldAsync(3);
        Assert.Equal([3], list.Selection.SelectedIndexes);
        Tap(1);
        Tap(5);
        Tap(1);
        Assert.Equal([3, 5], list.Selection.SelectedIndexes);
        Assert.Equal(("Delete 2 files", "Delete 2"), (page.DeleteText, page.ShortDeleteText));
        // holding a marked row leaves it marked
        await HoldAsync(5);
        Assert.Equal([3, 5], list.Selection.SelectedIndexes);

        // two quick taps don't open a folder now
        Tap(0);
        Tap(0);
        Assert.False(page.Rows[0].IsOpen);
        Tap(3);
        Tap(5);
        Assert.Equal((0, false), (page.SelectedCount, list.IsMarking));

        // going back ends it as well, and only then leaves the page
        await HoldAsync(2);
        Assert.True(list.IsMarking);
        Press();
        Assert.Equal((0, false, true), (page.SelectedCount, list.IsMarking, _shell.Page == page));
        Press();
        Assert.NotSame(page, _shell.Page);

        void Press() => FoldersTests.Press(screen, PhysicalKey.Escape);

        void Tap(int row) => FoldersTests.Tap(screen, list, row);

        Task HoldAsync(int row) => FoldersTests.HoldAsync(screen, list, row);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Long_press_leaves_out_a_folder_that_was_only_opened(bool inPicture)
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        if (inPicture)
        {
            page.View = FolderView.Map;
            await ChartAsync<TreemapView>(screen);
            page.LookAt(page.Rows[0].Index);
            page.View = FolderView.List;
            screen.Settle();
        }
        else
        {
            Tap(screen, list, 0);
            Tap(screen, list, 0);
        }

        Assert.True(page.Rows[0].IsOpen);
        Assert.Equal(inPicture ? [] : [0], list.Selection.SelectedIndexes);
        await HoldAsync(screen, list, 3);
        Tap(screen, list, 4);
        // the folder around them would take everything else in it along
        Assert.Equal([3, 4], list.Selection.SelectedIndexes);
        Assert.Equal("Delete 2 items", page.DeleteText);
    }

    [AvaloniaTheory]
    [InlineData(412, 915, true)]
    [InlineData(915, 412, true)]
    [InlineData(1280, 820, false)]
    public async Task Coming_back_shows_the_place_and_marks_it_only_in_a_large_picture(int width, int height, bool isPhone)
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var folder = page.Rows[^3].Index;
        page.View = FolderView.Map;
        page.LookAt(FileTree.Root, folder);
        await ChartAsync<TreemapView>(screen);
        Assert.Equal(isPhone ? (null, "Delete") : (folder, $"Delete {page.Tree.Name(folder)}"), (page.Marked, page.DeleteText));

        page.View = FolderView.List;
        Check();
        _shell.OpenSearch();
        screen.Settle();
        Assert.True(_shell.Back());
        await page.Loaded;
        Check();

        // the map agrees with the list, also when the search was opened from there
        page.View = FolderView.Map;
        await ChartAsync<TreemapView>(screen);
        Assert.Equal(isPhone ? null : folder, page.Marked);
        // what the user marks goes along to the ring
        var marked = page.Rows[0].Index;
        await MarkAsync(screen, marked);
        Assert.Equal(marked, page.Marked);
        page.View = FolderView.Ring;
        await ChartAsync<PieChart>(screen);
        Assert.Equal(marked, page.Marked);
        _shell.OpenSearch();
        screen.Settle();
        Assert.True(_shell.Back());
        await ChartAsync<PieChart>(screen);
        Assert.Equal(isPhone ? null : marked, page.Marked);

        void Check()
        {
            screen.Settle();
            var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
            Assert.Equal((0, "Delete"), (list.Selection.Count, page.DeleteText));
            Assert.False(screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Delete").IsEffectivelyEnabled);
            var row = list.ContainerFromIndex(page.Rows.Count - 3)!;
            Assert.InRange(row.TranslatePoint(default, list)!.Value.Y, 0, list.Bounds.Height - row.Bounds.Height);
            Assert.Contains(":focus-visible", row.Classes);
        }
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map, FolderView.Ring)]
    [InlineData(FolderView.Ring, FolderView.Map)]
    public async Task On_a_phone_only_the_user_marks_something(FolderView first, FolderView second)
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var videos = page.Rows[0].Index;
        var part = page.Tree.Children(videos).First + 40;
        _shell.OpenSearch();
        _shell.Search!.Files.ShowInFolders(new FileRow(_shell.Scan!, part));
        await CheckNothingAsync(part);
        foreach (var view in new[] { first, second, FolderView.List, second, first })
            await ShowAsync(view, part);
        await SearchAsync(part);
        await ShowAsync(second, part);
        await SearchAsync(part);
        await ShowAsync(FolderView.List, part);
        await SearchAsync(part);
        await ShowAsync(first, part);

        Button("Up").Focus();
        await PressAsync(PhysicalKey.Enter, videos);
        await PressAsync(PhysicalKey.Enter, null);
        Assert.True(_shell.Back());
        await CheckNothingAsync(videos);
        await PressAsync(PhysicalKey.Enter, null);
        await PressAsync(PhysicalKey.Backspace, videos);
        await ShowAsync(second, videos);
        await ShowAsync(first, videos);

        // a large picture marks where the user comes from, but not only because it got larger
        await ResizeAsync(1280, 820);
        await CheckNothingAsync(videos);
        foreach (var view in new[] { first, FolderView.List })
        {
            page.View = first;
            page.LookAt(videos);
            await ReadyAsync();
            Assert.True(_shell.Back());
            page.View = view;
            await ReadyAsync();
            Assert.Equal((view == FolderView.List ? 0 : 1, videos), (page.SelectedCount, _shell.Scan!.Selected));
            await ResizeAsync(412, 915);
            await CheckNothingAsync(videos);
            await ResizeAsync(1280, 820);
            await CheckNothingAsync(videos);
        }

        // what the user marked stays, wherever it is shown
        await ResizeAsync(412, 915);
        Tap(screen, List(), 1);
        var marked = page.Rows[1].Index;
        foreach (var view in new[] { FolderView.List, first, second, FolderView.List })
        {
            page.View = view;
            await ReadyAsync();
            await ResizeAsync(1280, 820);
            await ResizeAsync(915, 412);
            await ResizeAsync(412, 915);
            Assert.Equal((1, marked, true), (page.SelectedCount, _shell.Scan!.Selected, Button("Delete").IsEffectivelyEnabled));
        }

        await SearchAsync(marked);

        RowList List() => screen.Window.GetVisualDescendants().OfType<RowList>().Single();

        Button Button(string name) => screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

        async Task ReadyAsync()
        {
            await page.Loaded;
            screen.Settle();
            if (!page.IsList)
                await ChartAsync<EntryChart>(screen);
        }

        async Task ShowAsync(FolderView view, int? place)
        {
            page.View = view;
            await CheckNothingAsync(place);
        }

        async Task SearchAsync(int? place)
        {
            _shell.OpenSearch();
            screen.Settle();
            Assert.True(_shell.Back());
            await CheckNothingAsync(place);
        }

        async Task PressAsync(PhysicalKey key, int? place)
        {
            Press(screen, key);
            await CheckNothingAsync(place);
            if (place is not null)
                Assert.Equal(place, Assert.IsAssignableFrom<ChartItem>(screen.Window.FocusManager!.GetFocusedElement()).Index);
        }

        async Task ResizeAsync(double width, double height)
        {
            (screen.Window.Width, screen.Window.Height) = (width, height);
            await ReadyAsync();
        }

        async Task CheckNothingAsync(int? place)
        {
            await ReadyAsync();
            var chart = screen.Window.GetVisualDescendants().OfType<EntryChart>().SingleOrDefault();
            Assert.Equal((0, null, null, "Delete"), (List().Selection.Count, chart?.Selected, page.Marked, page.DeleteText));
            Assert.False(Button("Delete").IsEffectivelyEnabled);
            // it still shows where that is
            Assert.Equal(place, _shell.Scan!.Selected);
            if (chart is not null)
                Assert.Equal(place, chart.Place);
        }
    }

    [AvaloniaFact]
    public async Task Row_with_only_the_focus_answers_the_keys_but_is_never_deleted()
    {
        var page = await ScanAsync();
        page.LookAt(FileTree.Root, page.Rows[0].Index);
        using var screen = new Screen(new MainView(_shell), 412, 915);
        await page.Loaded;
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        Check(0, false);
        Press(screen, PhysicalKey.Delete);
        Assert.Null(_shell.Dialog);
        Press(screen, PhysicalKey.ArrowRight);
        Check(0, true);
        Press(screen, PhysicalKey.ArrowRight);
        Check(1, true);
        Press(screen, PhysicalKey.Backspace);
        Check(0, true);
        Press(screen, PhysicalKey.ArrowLeft);
        Check(0, false);
        Press(screen, PhysicalKey.Enter);
        Check(0, true);

        void Check(int row, bool isOpen)
        {
            screen.Settle();
            var focused = Assert.IsType<ListBoxItem>(screen.Window.FocusManager!.GetFocusedElement());
            Assert.Equal((row, isOpen, 0), (list.IndexFromContainer(focused), page.Rows[0].IsOpen, page.SelectedCount));
        }
    }

    [AvaloniaFact]
    public async Task Thumb_at_the_edge_leaves_the_rows_to_the_other_fingers()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        var thumb = screen.Window.TouchBegin(new Point(2, 2));
        await HoldAsync(screen, list, 1);
        Tap(screen, list, 3);
        Assert.Equal([1, 3], list.Selection.SelectedIndexes);
        screen.Window.TouchEnd(thumb, new Point(2, 2));
        Tap(screen, list, 1);
        Assert.Equal([3], list.Selection.SelectedIndexes);
    }

    [AvaloniaFact]
    public async Task Finger_that_the_system_took_away_never_blocks_the_next_one()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        var thumb = screen.Window.TouchBegin(new Point(2, 2));
        // Android only says that the first one is gone
        screen.Window.TouchBegin(Place(screen, list, 5));
        screen.Window.TouchEnd(thumb, new Point(2, 2));

        await HoldAsync(screen, list, 1);
        Tap(screen, list, 3);
        Assert.Equal([1, 3], list.Selection.SelectedIndexes);
        Tap(screen, list, 1);
        Tap(screen, list, 3);
        Assert.Equal((0, false), (page.SelectedCount, list.IsMarking));
    }

    [AvaloniaFact]
    public async Task Row_that_shows_another_entry_since_the_press_is_not_marked()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        var held = false;
        list.AddHandler(InputElement.HoldingEvent, (_, e) => held |= e.HoldingState == HoldingState.Started, handledEventsToo: true);

        var place = Place(screen, list, 3);
        var finger = screen.Window.TouchBegin(place);
        page.Rows[3] = page.Rows[5];
        screen.Settle();
        await Wait.UntilAsync(() => held);
        screen.Window.TouchEnd(finger, place);
        screen.Settle();
        Assert.Equal((0, false), (page.SelectedCount, list.IsMarking));

        // the next press counts again
        Tap(screen, list, 3);
        Assert.Equal([3], list.Selection.SelectedIndexes);
    }

    [AvaloniaFact]
    public async Task Finger_that_rests_before_it_scrolls_marks_nothing()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 520);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        await ScrollAsync(1);
        Assert.Equal((0, false, null), (page.SelectedCount, list.IsMarking, _shell.Scan!.Selected));

        // what was marked before stays
        await HoldAsync(screen, list, 1);
        await ScrollAsync(1);
        Assert.Equal([1], list.Selection.SelectedIndexes);
        await ScrollAsync(2);
        Assert.Equal([1], list.Selection.SelectedIndexes);

        async Task ScrollAsync(int row)
        {
            var held = false;
            list.AddHandler(InputElement.HoldingEvent, (_, e) => held |= e.HoldingState == HoldingState.Started, handledEventsToo: true);
            var place = Place(screen, list, row);
            var finger = screen.Window.TouchBegin(place);
            await Wait.UntilAsync(() => held);
            Assert.True(list.Selection.IsSelected(row));
            screen.Window.TouchMove(finger, place - new Point(0, 30));
            screen.Window.TouchMove(finger, place - new Point(0, 60));
            // so that the list doesn't roll on
            await Task.Delay(300);
            screen.Window.TouchEnd(finger, place - new Point(0, 60));
            screen.Settle();
            Assert.True(list.Scroll!.Offset.Y > 0);
            list.Scroll.Offset = default;
            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Second_finger_that_scrolls_leaves_no_mark_out_of_sight()
    {
        var page = ShowMany(200);
        await page.Loaded;
        await page.OpenAsync(page.Rows[0]);
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        list.Selection.Clear();
        var (place, other) = (Place(screen, list, 1), Place(screen, list, 9));
        var first = screen.Window.TouchBegin(place);
        await Wait.UntilAsync(() => list.Selection.IsSelected(1));
        for (var i = 0; i < 4; i++)
        {
            var second = screen.Window.TouchBegin(other);
            // resting first, so that it could mark a row as well
            await Task.Delay(400);
            screen.Settle();
            for (var y = 20; y <= 400; y += 20)
                screen.Window.TouchMove(second, other - new Point(0, y));
            // so that the list doesn't roll on
            await Task.Delay(300);
            screen.Window.TouchEnd(second, other - new Point(0, 400));
            screen.Settle();
        }

        Assert.InRange(list.Scroll!.Offset.Y, 1000, 10_000);
        screen.Window.TouchEnd(first, place);
        screen.Settle();
        Assert.Equal((0, false), (page.SelectedCount, list.IsMarking));

        // the next finger counts again
        screen.Window.TouchEnd(screen.Window.TouchBegin(other), other);
        screen.Settle();
        Assert.Equal(1, page.SelectedCount);
    }

    [AvaloniaFact]
    public async Task Unmarked_row_is_not_marked_again_in_a_picture_or_after_the_search()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        await HoldAsync(screen, list, 1);
        Assert.Equal(page.Rows[1].Index, _shell.Scan!.Selected);
        Tap(screen, list, 1);
        page.View = FolderView.Map;
        var map = await ChartAsync<TreemapView>(screen);
        Assert.Equal((null, null, "Delete"), (map.Selected, page.Marked, page.DeleteText));

        page.View = FolderView.List;
        screen.Settle();
        _shell.OpenSearch();
        screen.Settle();
        _shell.Back();
        await page.Loaded;
        screen.Settle();
        Assert.Equal((page, 0), (_shell.Page, page.SelectedCount));
    }

    [AvaloniaFact]
    public async Task Rows_are_marked_with_the_keyboard_after_a_long_press()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        await HoldAsync(screen, list, 2);
        list.ContainerFromIndex(2)!.Focus();
        // the first key after the finger already counts
        Press(screen, PhysicalKey.Space);
        Assert.Equal((0, false), (page.SelectedCount, list.IsMarking));

        await HoldAsync(screen, list, 2);
        // the way to a row marks and unmarks nothing
        Press(screen, PhysicalKey.ArrowDown);
        Press(screen, PhysicalKey.ArrowDown);
        Press(screen, PhysicalKey.ArrowDown);
        Press(screen, PhysicalKey.ArrowUp);
        Assert.Equal([2], list.Selection.SelectedIndexes);
        Assert.True(list.ContainerFromIndex(4)!.IsFocused);
        Assert.Contains(":focus-visible", list.ContainerFromIndex(4)!.Classes);
        Assert.True(page.Rows[2].CanOpen && page.Rows[4].CanOpen);
        Press(screen, PhysicalKey.Enter);
        Assert.Equal([2, 4], list.Selection.SelectedIndexes);
        Assert.False(page.Rows[2].IsOpen || page.Rows[4].IsOpen);
        Press(screen, PhysicalKey.Space);
        Assert.Equal([2], list.Selection.SelectedIndexes);
        Press(screen, PhysicalKey.End);
        Assert.True(list.ContainerFromIndex(page.Rows.Count - 1)!.IsFocused);
        Assert.Equal([2], list.Selection.SelectedIndexes);

        Press(screen, PhysicalKey.Escape);
        Press(screen, PhysicalKey.ArrowUp);
        Assert.Equal([page.Rows.Count - 2], list.Selection.SelectedIndexes);
    }

    [AvaloniaFact]
    public async Task Found_files_are_marked_with_the_keyboard_after_a_long_press()
    {
        await ScanAsync();
        _shell.OpenSearch();
        var page = (SearchPage)_shell.Page;
        page.Text = "part";
        await page.Loaded;
        using var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        await HoldAsync(screen, list, 1);
        list.ContainerFromIndex(1)!.Focus();
        Press(screen, PhysicalKey.ArrowDown);
        Press(screen, PhysicalKey.Enter);
        Assert.Same(page, _shell.Page);
        Assert.Equal([1, 2], list.Selection.SelectedIndexes);
    }

    private static TreeRow? Focused(Screen screen) => (screen.Window.FocusManager?.GetFocusedElement() as ListBoxItem)?.DataContext as TreeRow;

    private static void Press(Screen screen, PhysicalKey key)
    {
        screen.Window.KeyPressQwerty(key, RawInputModifiers.None);
        screen.Settle();
    }

    private static Point Place(Screen screen, RowList list, int row) => screen.PointIn(list.ContainerFromIndex(row)!);

    private static void Tap(Screen screen, RowList list, int row)
    {
        var place = Place(screen, list, row);
        screen.Window.TouchEnd(screen.Window.TouchBegin(place), place);
        screen.Settle();
    }

    private static async Task HoldAsync(Screen screen, RowList list, int row)
    {
        var place = Place(screen, list, row);
        var finger = screen.Window.TouchBegin(place);
        await Wait.UntilAsync(() => list.IsMarking && list.Selection.IsSelected(row));
        await Task.Delay(400);
        screen.Window.TouchEnd(finger, place);
        screen.Settle();
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map, 360, 640)]
    [InlineData(FolderView.Map, 640, 360)]
    [InlineData(FolderView.Ring, 640, 360)]
    public async Task Arrow_keys_never_stop_under_the_fade(FolderView view, int width, int height)
    {
        var page = await ScanAsync();
        page.View = view;
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var chart = await ChartAsync<EntryChart>(screen);
        var picture = screen.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Picture");
        var more = screen.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "More");
        chart.Focus();
        var stops = 0;
        foreach (var key in Enumerable.Repeat(PhysicalKey.ArrowDown, 12).Concat(Enumerable.Repeat(PhysicalKey.ArrowRight, 12)).Concat(Enumerable.Repeat(PhysicalKey.ArrowUp, 12)))
        {
            Press(screen, key);
            var item = Assert.IsAssignableFrom<ChartItem>(screen.Window.FocusManager!.GetFocusedElement());
            if (!more.IsVisible || Shape(item) is not { } shape || shape.Height > picture.Viewport.Height - more.Height)
                continue;
            stops++;
            Assert.True(shape.Bottom <= picture.Viewport.Height - more.Height + 1, $"{item.Label} ends at {shape.Bottom} of {picture.Viewport.Height}");
        }

        Assert.NotEqual(0, stops);

        Rect? Shape(ChartItem item) => item.TransformToVisual(picture) is { } way ? new Rect(item.Bounds.Size).TransformToAABB(way) : null;
    }

    [AvaloniaTheory]
    [InlineData(1280, 600)]
    [InlineData(412, 640)]
    public async Task Rows_line_up_and_fade_out_while_there_are_more_below(int width, int height)
    {
        var page = await ScanAsync();
        await page.OpenAsync(Row(page, "Videos"));
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        var scroller = (ScrollViewer)list.Scroll!;
        var fade = list.GetVisualDescendants().OfType<MoreBelow>().Single();
        Assert.True(fade.IsVisible);

        var rows = list.GetRealizedContainers().ToList();
        Assert.Contains(rows, row => row.DataContext is TreeRow { CanOpen: true });
        Assert.Contains(rows, row => row.DataContext is TreeRow { CanOpen: false });
        if (width > 720)
        {
            Assert.All(rows, row => Assert.Equal((44, list.Bounds.Width - 8), (row.Bounds.Height, row.Bounds.Right)));
            Assert.Equal(Left("Name"), Left(page.Rows[0].Name), 1.0);
        }

        // the row with the focus is never under the fade, but one that was clicked stays where it is
        var last = rows.Last(row => End(row) < scroller.Viewport.Height);
        Assert.True(End(last) > scroller.Viewport.Height - fade.Height);
        var place = screen.PointIn(last);
        screen.Window.MouseDown(place, MouseButton.Left);
        screen.Window.MouseUp(place, MouseButton.Left);
        screen.Settle();
        Assert.Equal((true, 0), (((ListBoxItem)last).IsSelected, scroller.Offset.Y));
        for (var i = 0; i < 3; i++)
        {
            Press(screen, PhysicalKey.ArrowDown);
            Assert.True(!fade.IsVisible || End((Control)screen.Window.FocusManager!.GetFocusedElement()!) <= scroller.Viewport.Height - fade.Height + 1);
        }

        Press(screen, PhysicalKey.End);
        Assert.False(fade.IsVisible);

        double End(Control row) => row.TranslatePoint(new Point(0, row.Bounds.Height), scroller)!.Value.Y;
        double Left(string text) => screen.Window.GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.Text == text && block.IsEffectivelyVisible).TranslatePoint(default, screen.Window)!.Value.X;
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map, 1280, 800)]
    [InlineData(FolderView.Map, 900, 600)]
    [InlineData(FolderView.Ring, 1280, 800)]
    [InlineData(FolderView.Ring, 900, 600)]
    public async Task Pictures_use_the_room_of_every_window(FolderView view, int width, int height)
    {
        var page = await ScanAsync();
        page.View = view;
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var chart = await ChartAsync<EntryChart>(screen);
        screen.Capture($"folders-room-{view.ToString().ToLowerInvariant()}-{width}");
        var picture = screen.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Picture");
        if (chart is TreemapView)
        {
            Assert.True(picture.Extent.Height <= picture.Viewport.Height, $"{picture.Extent} in {picture.Viewport}");
            Assert.Single(chart.GetVisualDescendants().OfType<ChartLegend>().Single().Children.Select(part => part.Bounds.Y).Distinct());
            Assert.True(chart.GetVisualDescendants().OfType<ChartItem>().Max(tile => tile.Bounds.Bottom) >= 150);
            return;
        }

        var (ring, lines) = (Place(chart.GetVisualChildren().OfType<Control>().Single(part => part.GetType().Name == "Ring")), chart.GetVisualDescendants().OfType<ChartItem>().Select(Place).ToList());
        Assert.True(ring.Top >= 0 && ring.Bottom <= picture.Viewport.Height, $"{ring} in {picture.Viewport}");
        Assert.Equal(ring.Left, picture.Viewport.Width - lines[0].Right, 1.0);

        Rect Place(Control part) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(picture)!.Value);
    }

    /// <summary>The picture on screen, when it is ready.</summary>
    private static async Task<T> ChartAsync<T>(Screen screen) where T : EntryChart
    {
        // the first round only finds out how much room there is
        for (var round = 0; round < 3; round++)
        {
            screen.Settle();
            await screen.Window.GetVisualDescendants().OfType<T>().Single().Ready;
        }

        screen.Settle();
        return screen.Window.GetVisualDescendants().OfType<T>().Single();
    }

    /// <summary>What the arrow keys or a finger do.</summary>
    private static async Task MarkAsync(Screen screen, int entry)
    {
        var chart = await ChartAsync<EntryChart>(screen);
        chart.GetVisualDescendants().OfType<ChartItem>().Single(item => !item.IsGroup && item.Index == entry).Focus();
        screen.Settle();
    }

    [AvaloniaFact]
    public async Task A_million_entries_scroll_with_few_rows_alive()
    {
        await Timing.CheckAsync(async () =>
        {
            // a short list shows how fast the PC is at the moment; it comes last, because the first list takes longer
            var many = await TimeListAsync(1_000_000);
            var few = await TimeListAsync(10_000);
            var times = $"open {many.Open:0} ms, close {many.Close:0} ms, jump {many.Jump:0} ms, slowest {many.Slowest:0} ms, in a short list {few.Jump:0} ms";
            if (Environment.GetEnvironmentVariable("SUKOD_SHOTS") is { } shots)
                File.WriteAllText(Path.Combine(shots, "million.txt"), times);
            return (Math.Max(many.Open, many.Close) < few.Jump * 40 && many.Jump < few.Jump * 4 && many.Slowest < few.Jump * 12, times);
        });
    }

    /// <summary>Milliseconds to open and close a folder, and for the middle one and the slowest one of the jumps in it.</summary>
    private async Task<(double Open, double Close, double Jump, double Slowest)> TimeListAsync(int count)
    {
        var page = ShowMany(count);
        await page.Loaded;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();

        var clock = Stopwatch.StartNew();
        await page.OpenAsync(page.Rows[0]);
        screen.Settle();
        var open = clock.Elapsed.TotalMilliseconds;
        Assert.Equal(count + 1, page.Rows.Count);

        // from single rows up to far jumps
        var jumps = new List<double>();
        for (var step = 1; step <= 20; step++)
        {
            clock.Restart();
            list.ScrollIntoView(step <= 10 ? step * 6 : step * (count / 22));
            screen.Settle();
            if (step > 10)
                jumps.Add(clock.Elapsed.TotalMilliseconds);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 60);
        }

        clock.Restart();
        page.Close(page.Rows[0]);
        screen.Settle();
        var close = clock.Elapsed.TotalMilliseconds;
        Assert.Single(page.Rows);
        return (open, close, jumps.Order().ElementAt(jumps.Count / 2), jumps.Max());
    }

    /// <summary>The default selection of a list compares every marked row with every other one, which would take minutes.</summary>
    [AvaloniaFact]
    public async Task Hundred_thousand_marked_rows_are_let_go_at_once()
    {
        const int Count = 100_000;
        var page = ShowMany(Count);
        await page.Loaded;
        _shell.Show(page);
        await page.OpenAsync(page.Rows[0]);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();

        var times = new List<string>();
        Time("mark", list.SelectAll);
        Assert.Equal(Count + 1, page.SelectedCount);
        Time("mark one", () => list.SelectedIndex = 5);
        Assert.Equal(1, page.SelectedCount);
        list.SelectAll();
        Time("close", () => page.Close(page.Rows[0]));
        Assert.Equal(1, page.SelectedCount);
        await page.OpenAsync(page.Rows[0]);
        list.SelectAll();
        for (var i = 1; i <= Count; i += 1000)
            page.Tree.Remove(page.Rows[i].Index);
        Time("delete", _shell.Scan!.ReportChange);
        Assert.Equal(Count + 1 - Count / 1000, page.SelectedCount);
        if (Environment.GetEnvironmentVariable("SUKOD_SHOTS") is { } shots)
            File.WriteAllLines(Path.Combine(shots, "marked-folders.txt"), times);

        void Time(string name, Action action)
        {
            var clock = Stopwatch.StartNew();
            action();
            screen.Settle();
            times.Add($"{name} {clock.ElapsedMilliseconds} ms");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), times[^1]);
        }
    }

    /// <summary>One folder with many generated files.</summary>
    [AvaloniaTheory]
    [InlineData(412, 915, false)]
    [InlineData(412, 915, true)]
    [InlineData(1280, 820, false)]
    [InlineData(1280, 820, true)]
    public async Task Folder_is_never_marked_in_place_of_a_file_whose_row_is_on_its_way(int width, int height, bool closes)
    {
        const int Count = 200_000;
        var page = ShowMany(Count);
        await page.Loaded;
        var folder = page.Rows[0];
        page.LookAt(folder.Index);
        page.View = FolderView.Ring;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), width, height);
        await ChartAsync<PieChart>(screen);
        var file = folder.Index + Count;
        await MarkAsync(screen, file);
        Assert.Equal(file, page.Marked);
        var marked = new List<object?>();
        screen.Window.GetVisualDescendants().OfType<RowList>().Single().SelectionChanged += (_, e) => marked.AddRange(e.AddedItems.Cast<object?>());

        page.View = FolderView.List;
        Assert.Equal((true, 1), (folder.IsOpen, page.Rows.Count));
        if (closes)
        {
            page.Close(folder);
        }
        else
        {
            page.View = FolderView.Ring;
            page.View = FolderView.List;
            await Wait.UntilAsync(() => page.Rows.Count > 1);
        }

        // longer than the rows need
        await Task.Delay(300);
        screen.Settle();
        Assert.DoesNotContain(folder, marked);
        Assert.Equal((folder.Index, file), (_shell.Scan!.Folder, _shell.Scan.Selected));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Coming_back_to_a_huge_folder_keeps_what_was_marked_meanwhile(bool marked)
    {
        var tree = new FileTree(@"S:\");
        var folder = tree.AddChildren(FileTree.Root, [new NewEntry("Many", 0, 0, 0, EntryFlags.Folder), new NewEntry("Notes.txt", 5, 5, 1, EntryFlags.None)]);
        tree.AddChildren(folder, Enumerable.Range(0, 200_000).Select(i => new NewEntry($"{i}.bin", 100, 100, 1, EntryFlags.None)).ToArray());
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        page.View = FolderView.Map;
        page.LookAt(folder);
        page.View = FolderView.List;
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        Assert.Equal((2, 0), (page.Rows.Count, page.SelectedCount));
        if (marked)
            list.Selection.Select(1);
        await Wait.UntilAsync(() => page.Rows.Count > 2);
        await Task.Delay(100);
        screen.Settle();
        Assert.Equal(marked ? ["Notes.txt"] : [], list.Selection.SelectedItems.Cast<TreeRow>().Select(row => row.Name));
        if (!marked)
            Assert.Equal("Many", Focused(screen)?.Name);
    }

    private FoldersPage ShowMany(int count)
    {
        var tree = new FileTree(@"S:\");
        var folder = tree.AddChildren(FileTree.Root, [new NewEntry("Many", 0, 0, 0, EntryFlags.Folder)]);
        tree.AddChildren(folder, Enumerable.Range(0, count)
            .Select(i => new NewEntry($"Sample {i:0000000}.bin", i * 100L, i * 100L, 1, EntryFlags.None)).ToArray());
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        return (FoldersPage)_shell.Tabs[2].Page;
    }
}
