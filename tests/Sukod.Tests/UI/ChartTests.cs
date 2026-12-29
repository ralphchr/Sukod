using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class ChartTests
{
    private static Task<ScanResult> SampleDriveScan() => Scanner.ScanAsync(
        new ScanRequest(SamplePlatform.Drive, AccessMode.Standard, new SampleDrive()), null, TestContext.Current.CancellationToken);

    private static async Task<FileTree> SampleDriveTree() => (await SampleDriveScan()).Tree;

    /// <summary>Two folders, two files, and two entries that are too small to see.</summary>
    private static FileTree SmallTree()
    {
        var tree = new FileTree(@"X:\");
        var first = tree.AddChildren(FileTree.Root,
        [
            new("films", 0, 0, 0, EntryFlags.Folder), new("music", 0, 0, 0, EntryFlags.Folder), new("photo.jpg", 200, 200, 0, 0),
            new("notes.txt", 100, 100, 0, 0), new("tiny", 0, 0, 0, 0), new("nothing", 0, 0, 0, EntryFlags.Folder),
        ]);
        tree.AddChildren(first, [new("a.mp4", 300, 300, 0, 0), new("b.mp4", 100, 100, 0, 0)]);
        tree.AddChildren(first + 1, [new("c.mp3", 300, 300, 0, 0)]);
        tree.Complete();
        return tree;
    }

    private static int Find(FileTree tree, string name) => Enumerable.Range(1, tree.Count - 1).Single(i => tree.Name(i) == name);

    private static ChartItem[] Items(EntryChart chart) => chart.GetVisualDescendants().OfType<ChartItem>().ToArray();

    private static ChartItem Item(EntryChart chart, string label) => Items(chart).Single(item => item.Label == label);

    private static EntryChart Create(Type kind, FileTree tree)
    {
        var chart = (EntryChart)Activator.CreateInstance(kind)!;
        chart.Tree = tree;
        chart.IsIncomplete = _ => false;
        return chart;
    }

    /// <summary>The sizes added up for the filter, which are large and must not be kept without a reason.</summary>
    private static object? Content(EntryChart chart) => new[] { "_content", "_shown" }
        .Select(name => typeof(EntryChart).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(chart)).FirstOrDefault(value => value is not null);

    private static string?[] Shown(EntryChart chart) =>
        chart.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();

    /// <summary>The line in words below the picture.</summary>
    private static string? Details(EntryChart chart) => chart.GetVisualChildren().OfType<TextBlock>().Single().Text;

    private static void Press(Screen screen, Key key) => screen.Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);

    /// <summary>Waits until the current folder is on screen.</summary>
    private static async Task Show(Screen screen, EntryChart chart)
    {
        // the first round only finds out how much room there is
        for (var round = 0; round < 2; round++)
        {
            screen.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await chart.Ready;
        }

        screen.Window.UpdateLayout();
    }

    private static Point Middle(Screen screen, Visual target) =>
        target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), screen.Window)!.Value;

    private static void Click(Screen screen, Visual target, MouseButton button = MouseButton.Left)
    {
        var place = screen.PointIn(target);
        screen.Window.MouseMove(place);
        screen.Window.MouseDown(place, button);
        screen.Window.MouseUp(place, button);
    }

    [AvaloniaTheory]
    [InlineData(false, 960, 600)]
    [InlineData(true, 960, 600)]
    [InlineData(false, 380, 640)]
    [InlineData(true, 380, 640)]
    public async Task Pie_of_a_drive_can_be_read(bool dark, int width, int height)
    {
        var tree = await SampleDriveTree();
        var chart = new PieChart { Tree = tree, IsIncomplete = _ => false, Margin = new Thickness(16) };
        using var screen = new Screen(new Border { Classes = { "card" }, Padding = default, Margin = new Thickness(16), Child = chart }, width, height, dark);
        await Show(screen, chart);
        var name = $"pie-{width}{(dark ? "-dark" : "")}";
        screen.Capture(name);

        Assert.Equal(7, Items(chart).Length);
        Assert.Contains(chart.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Folder, mostly videos");
        Assert.Contains(chart.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "System");
        screen.CheckText(name);
        Assert.All(chart.GetVisualDescendants().OfType<TextBlock>(), text => Assert.True(text.FontSize >= 13));
    }

    [AvaloniaTheory]
    [InlineData(false, 960, 600)]
    [InlineData(true, 960, 600)]
    [InlineData(false, 380, 560)]
    [InlineData(true, 380, 560)]
    public async Task Treemap_of_a_drive_can_be_read(bool dark, int width, int height)
    {
        var tree = await SampleDriveTree();
        var chart = new TreemapView { Tree = tree, IsIncomplete = _ => false, Margin = new Thickness(16) };
        using var screen = new Screen(new Border { Classes = { "card" }, Padding = default, Margin = new Thickness(16), Child = chart }, width, height, dark);
        await Show(screen, chart);
        var name = $"treemap-{width}{(dark ? "-dark" : "")}";
        screen.Capture(name);

        Assert.Equal(
            tree.Children(FileTree.Root).Count, Items(chart).Sum(item => item.IsGroup ? int.Parse(item.Label.Split(' ')[0]) : 1));
        screen.CheckText(name);
        Assert.All(chart.GetVisualDescendants().OfType<TextBlock>(), text => Assert.True(text.FontSize >= 13));
        Assert.Contains(chart.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Videos" && text.FindAncestorOfType<ChartItem>() is not null);
    }

    /// <summary>Not every folder of the sample drive can be read.</summary>
    [AvaloniaTheory]
    [InlineData(typeof(TreemapView), false, 960)]
    [InlineData(typeof(TreemapView), true, 960)]
    [InlineData(typeof(TreemapView), false, 380)]
    [InlineData(typeof(PieChart), false, 960)]
    [InlineData(typeof(PieChart), true, 960)]
    [InlineData(typeof(PieChart), false, 380)]
    public async Task An_incomplete_scan_can_be_read(Type kind, bool dark, int width)
    {
        var scan = new OpenScan(await SampleDriveScan(), "Sample");
        var chart = Create(kind, scan.Tree);
        (chart.IsIncomplete, chart.Margin) = (scan.IsIncomplete, new Thickness(16));
        using var screen = new Screen(new Border { Classes = { "card" }, Padding = default, Margin = new Thickness(16), Child = chart }, width, 640, dark);
        await Show(screen, chart);
        var name = $"{(chart is PieChart ? "pie" : "treemap")}-incomplete-{width}{(dark ? "-dark" : "")}";
        screen.Capture(name);

        Assert.StartsWith($"{scan.Tree.RootPath} holds at least {ByteSize.Format(scan.Tree.Size(FileTree.Root))}", AutomationProperties.GetName(chart));
        Assert.Contains(Shown(chart), text => text?.Contains("at least") == true);
        Assert.Contains(Items(chart), item => item.IsIncomplete);
        Assert.Contains(Items(chart), item => !item.IsIncomplete);
        screen.CheckText(name);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Folders_open_and_close_with_pointer_and_keyboard(Type kind)
    {
        var tree = SmallTree();
        var (films, music) = (Find(tree, "films"), Find(tree, "music"));
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        // pressing marks an entry before it opens
        var places = new List<(int, int?)>();
        chart.PlaceChanged += (_, _) => places.Add((chart.Folder, chart.Selected));

        Click(screen, Item(chart, "films"));
        await Show(screen, chart);
        Assert.Equal(["a.mp4", "b.mp4"], Items(chart).Select(item => item.Label));

        (chart.Folder, chart.Selected) = (FileTree.Root, films);
        await Show(screen, chart);
        Assert.True(Item(chart, "films").IsFocused);

        Item(chart, "music").Focus();
        Press(screen, Key.Enter);
        await Show(screen, chart);
        Assert.Equal(["c.mp3"], Items(chart).Select(item => item.Label));

        // nothing to open there
        Click(screen, Item(chart, "c.mp3"));
        Assert.Equal(
            [(FileTree.Root, films), (films, null), (FileTree.Root, music), (music, null), (music, Find(tree, "c.mp3"))],
            places);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Place_is_shown_and_read_out_but_not_marked_until_the_user_does_it(Type kind)
    {
        var tree = SmallTree();
        var (films, photo) = (Find(tree, "films"), Find(tree, "photo.jpg"));
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var places = new List<int?>();
        chart.PlaceChanged += (_, _) => places.Add(chart.Selected);
        var plain = screen.Capture();

        chart.Focus();
        (chart.Folder, chart.Place) = (films, null);
        (chart.Folder, chart.Place) = (FileTree.Root, photo);
        await Show(screen, chart);
        Assert.Equal((true, null, null), (Item(chart, "photo.jpg").IsFocused, chart.Selected, chart.Marked));
        Assert.Contains(Item(chart, "photo.jpg").Description, Shown(chart));
        Assert.Empty(places);
        var edge = Item(chart, "photo.jpg").TranslatePoint(new Point(20, 0), screen.Window)!.Value;
        var ringed = screen.Capture();
        Assert.Contains(Enumerable.Range((int)edge.Y, 5), y => plain[(int)edge.X, y] != ringed[(int)edge.X, y]);

        // a click on it marks it, although it has the focus already
        Click(screen, Item(chart, "photo.jpg"));
        Assert.Equal((photo, photo, null), (chart.Selected, chart.Marked, chart.Place));
        Assert.Equal([photo], places);

        // another entry ends it, and so does another folder
        (chart.Selected, chart.Place) = (null, films);
        Item(chart, "music").Focus();
        Assert.Equal((Find(tree, "music"), null), (chart.Marked, chart.Place));
        (chart.Selected, chart.Place) = (null, films);
        chart.Folder = films;
        Assert.Null(chart.Place);

        // a screen reader can still reach what is behind an open question
        await Show(screen, chart);
        chart.IsEnabled = false;
        Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(Item(chart, "a.mp4"))).Invoke();
        Assert.Null(chart.Selected);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView), 960, 600)]
    [InlineData(typeof(TreemapView), 380, 560)]
    [InlineData(typeof(PieChart), 960, 600)]
    public async Task Arrow_keys_reach_everything(Type kind, int width, int height)
    {
        var chart = Create(kind, await SampleDriveTree());
        using var screen = new Screen(chart, width, height);
        await Show(screen, chart);
        chart.Focus();
        Press(screen, Key.Down);
        var reached = new HashSet<ChartItem> { Items(chart)[0] };
        Assert.True(Items(chart)[0].IsFocused);

        for (var waiting = new Queue<ChartItem>(reached); waiting.TryDequeue(out var from);)
        {
            foreach (var arrow in new[] { Key.Left, Key.Right, Key.Up, Key.Down })
            {
                from.Focus();
                Press(screen, arrow);
                var next = Items(chart).Single(item => item.IsFocused);
                if (reached.Add(next))
                    waiting.Enqueue(next);
            }
        }

        // what is too small to be seen in a treemap is named in the line below it
        var hidden = Items(chart).Except(reached).ToArray();
        Assert.All(hidden, item => Assert.True(Math.Min(item.Bounds.Width, item.Bounds.Height) < 4, $"No key leads to {item.Label}"));
        chart.Selected = null;
        chart.Focus();
        Assert.All(hidden, item => Assert.EndsWith($". Too small to draw: {item.Label}, {ByteSize.Format(item.Size)}", Details(chart)));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Tab_stops_once(Type kind)
    {
        var chart = Create(kind, SmallTree());
        var (before, after) = (new Button { Content = "Before" }, new Button { Content = "After" });
        DockPanel.SetDock(before, Dock.Top);
        DockPanel.SetDock(after, Dock.Bottom);
        using var screen = new Screen(new DockPanel { Children = { before, after, chart } }, 600, 500);
        // the page order, not the order of the panel
        (before.TabIndex, chart.TabIndex, after.TabIndex) = (1, 2, 3);
        await Show(screen, chart);

        before.Focus();
        Press(screen, Key.Tab);
        Assert.Same(chart, screen.Window.FocusManager!.GetFocusedElement());
        Press(screen, Key.Right);
        Assert.Contains(Items(chart), item => item.IsFocused);
        Press(screen, Key.Tab);
        Assert.Same(after, screen.Window.FocusManager!.GetFocusedElement());
        screen.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.None, null);
        Assert.Same(chart, screen.Window.FocusManager!.GetFocusedElement());
        screen.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.None, null);
        Assert.Same(before, screen.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Says_what_is_pointed_at_or_marked(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        // the pie chart has the total in its middle and a line for the small ones
        var summary = chart is PieChart ? "" : @"X:\ holds 1000 B in 6 files. Too small to draw: 2 other items, 0 B";
        const string photo = "photo.jpg, Pictures, 200 B, 20% of this folder";
        Assert.Equal(summary, Details(chart));

        var changes = 0;
        chart.PlaceChanged += (_, _) => changes++;
        chart.Selected = Find(tree, "photo.jpg");
        Assert.Equal(photo, Details(chart));
        // the page that sets it already knows
        Assert.Equal(0, changes);

        screen.Window.MouseMove(Middle(screen, Item(chart, "notes.txt")));
        Assert.Equal("notes.txt, Documents, 100 B, 10% of this folder", Details(chart));
        screen.Window.MouseMove(new Point(-5, -5));
        Assert.Equal(photo, Details(chart));

        chart.Selected = null;
        Assert.Equal(summary, Details(chart));

        // a group is only marked while it has the focus
        Items(chart)[^1].Focus();
        Assert.Equal("2 other items, 0 B, 0% of this folder", Details(chart));
        chart.Focus();
        Assert.Equal(summary, Details(chart));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Marks_are_drawn_and_follow_the_theme(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        // just inside the edge of the entry
        var place = Item(chart, "films").TranslatePoint(new Point(Item(chart, "films").Bounds.Width / 2, 3), screen.Window)!.Value;
        Color Edge() => screen.Capture()[(int)place.X, (int)place.Y];
        var plain = Edge();

        screen.Window.MouseMove(place);
        var pointed = Edge();
        Assert.NotEqual(plain, pointed);
        screen.Window.MouseMove(new Point(-5, -5));
        Assert.Equal(plain, Edge());

        chart.Selected = Find(tree, "films");
        var marked = Edge();
        Assert.NotEqual(plain, marked);
        Assert.NotEqual(pointed, marked);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.NotEqual(marked, Edge());

        chart.Selected = null;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        Assert.Equal(plain, Edge());
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Screen_readers_get_every_entry_by_name(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);

        var list = ControlAutomationPeer.CreatePeerForElement(chart);
        Assert.Equal(AutomationControlType.List, list.GetAutomationControlType());
        Assert.StartsWith(@"X:\ holds 1000 B in 6 files", list.GetName());
        var items = list.GetChildren().Where(peer => peer.GetAutomationControlType() == AutomationControlType.ListItem).ToArray();
        Assert.Equal(
            [
                "films, folder, 400 B in 2 files, 40% of this folder",
                "music, folder, 300 B in 1 file, 30% of this folder",
                "photo.jpg, Pictures, 200 B, 20% of this folder",
                "notes.txt, Documents, 100 B, 10% of this folder",
                "2 other items, 0 B, 0% of this folder",
            ],
            items.Select(item => item.GetName().Replace(", mostly videos", "").Replace(", mostly audio", "")));

        Assert.IsAssignableFrom<IInvokeProvider>(items[0]).Invoke();
        Assert.Equal(Find(tree, "films"), chart.Folder);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Follows_the_filter_deletions_and_new_scans(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);

        chart.Filter = new EntryFilter { Text = "*.mp4" };
        await Show(screen, chart);
        Assert.Equal(["films"], Items(chart).Select(item => item.Label));
        Assert.Equal(@"400 B in X:\ match the filter", Details(chart));

        chart.Filter = new EntryFilter { Text = "missing" };
        await Show(screen, chart);
        Assert.Empty(Items(chart));
        Assert.Equal(@"Nothing in X:\ matches the filter", Details(chart));

        chart.Filter = EntryFilter.Everything;
        chart.Folder = Find(tree, "films");
        await Show(screen, chart);
        tree.Remove(Find(tree, "a.mp4"));
        chart.Refresh();
        await Show(screen, chart);
        Assert.Equal(["b.mp4"], Items(chart).Select(item => item.Label));

        tree.Remove(Find(tree, "b.mp4"));
        chart.Refresh();
        await Show(screen, chart);
        Assert.Empty(Items(chart));
        Assert.Equal("films is empty", Details(chart));

        chart.Tree = SmallTree();
        chart.IsIncomplete = _ => false;
        await Show(screen, chart);
        Assert.Equal((FileTree.Root, 5), (chart.Folder, Items(chart).Length));

        // a screen reader can still ask for the old entries while the new ones are prepared
        var last = ControlAutomationPeer.CreatePeerForElement(Items(chart)[3]);
        var empty = new FileTree(@"Y:\");
        empty.Complete();
        chart.Tree = empty;
        chart.IsIncomplete = _ => false;
        Assert.Equal("notes.txt, Documents, 100 B, 10% of this folder", last.GetName());
        await Show(screen, chart);
        Assert.Equal(@"Y:\ is empty", Details(chart));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task An_unknown_size_never_looks_complete(Type kind)
    {
        // like a cancelled scan: something deep inside was never reached, and one folder not at all
        var tree = SmallTree();
        var scan = new OpenScan(SavedScansTests.Result(tree), "Sample");
        tree.AddFlags(Find(tree, "nothing"), EntryFlags.Unreadable);
        var inside = Find(tree, "c.mp3");
        var chart = Create(kind, tree);
        chart.IsIncomplete = i => i == inside || i == Find(tree, "music") || scan.IsIncomplete(i);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);

        Assert.StartsWith(@"X:\ holds at least 1000 B in 6 files", AutomationProperties.GetName(chart));
        Assert.Equal(
            [
                "films, folder, mostly videos, 400 B in 2 files, 40% of what was read",
                "music, folder, mostly audio, at least 300 B in 1 file, 30% of what was read",
                "photo.jpg, Pictures, 200 B, 20% of what was read", "notes.txt, Documents, 100 B, 10% of what was read",
                "2 other items, unknown size",
            ],
            Items(chart).Select(item => item.Description.Contains("mostly") ? item.Description
                : item.Description.Replace("films, folder,", "films, folder, mostly videos,").Replace("music, folder,", "music, folder, mostly audio,")));
        Assert.Contains("at least 300 B", Shown(chart));
        Assert.Contains("400 B", Shown(chart));
        // the pie shows its total in the middle, and the treemap has no room for the last ones
        if (chart is PieChart)
            Assert.Superset(new HashSet<string?> { "at least", "unknown size" }, Shown(chart).ToHashSet());
        else
            Assert.EndsWith(". Too small to draw: 2 other items, unknown size", Details(chart));

        chart.Folder = Find(tree, "nothing");
        await Show(screen, chart);
        Assert.Equal("The content of nothing is unknown", Details(chart));
        chart.Folder = Find(tree, "films");
        await Show(screen, chart);
        Assert.StartsWith("films holds 400 B in 2 files", AutomationProperties.GetName(chart));
        Assert.DoesNotContain("at least", Shown(chart));

        // the list of a folder can end too early, although everything in it was read
        chart.IsIncomplete = i => i == Find(tree, "films");
        await Show(screen, chart);
        Assert.StartsWith("films holds at least 400 B in 2 files", AutomationProperties.GetName(chart));
        Assert.Equal("a.mp4, Videos, 300 B, 75% of what was read", Items(chart)[0].Description);
        Assert.Equal(chart is PieChart, Shown(chart).Contains("at least"));
        chart.IsIncomplete = i => i == Find(tree, "music");
        chart.Filter = new EntryFilter { Text = "missing" };
        chart.Folder = Find(tree, "music");
        await Show(screen, chart);
        Assert.Equal("Nothing that was read in music matches the filter", Details(chart));

        // the answers for one scan say nothing about the next, so without new ones nothing counts as complete
        chart.Filter = EntryFilter.Everything;
        chart.IsIncomplete = _ => false;
        chart.Tree = SmallTree();
        await Show(screen, chart);
        Assert.StartsWith(@"X:\ holds at least 1000 B in 6 files", AutomationProperties.GetName(chart));
        Assert.All(Items(chart), item => Assert.Matches("at least|unknown size", item.Description));
        chart.IsIncomplete = _ => false;
        await Show(screen, chart);
        Assert.StartsWith(@"X:\ holds 1000 B in 6 files", AutomationProperties.GetName(chart));
    }

    /// <summary>Holds the next picture back while the gate is closed, so that the old one stays on screen.</summary>
    private static Func<int, bool> Behind(ManualResetEventSlim gate) => _ =>
    {
        if (!Dispatcher.UIThread.CheckAccess())
            gate.Wait(TimeSpan.FromSeconds(20));
        return false;
    };

    /// <summary>Whatever is marked can be deleted, so it must always be an entry of the folder that is shown.</summary>
    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Old_entries_on_screen_do_nothing(Type kind)
    {
        var tree = SmallTree();
        var (films, music) = (Find(tree, "films"), Find(tree, "music"));
        using var gate = new ManualResetEventSlim(true);
        var chart = Create(kind, tree);
        chart.IsIncomplete = Behind(gate);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var places = new List<(int, int?)>();
        chart.PlaceChanged += (_, _) => places.Add((chart.Folder, chart.Selected));
        void Try(string label)
        {
            var old = Item(chart, label);
            old.Focus();
            Click(screen, old);
            Press(screen, Key.Enter);
            Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(old)).Invoke();
        }

        // while another folder is prepared
        gate.Reset();
        chart.Folder = films;
        Try("photo.jpg");
        Try("music");
        Assert.Equal((films, null), (chart.Folder, chart.Selected));
        gate.Set();
        await Show(screen, chart);
        Assert.Equal((films, null), (chart.Folder, chart.Selected));

        // a screen reader can keep an entry that is no longer there
        chart.Folder = FileTree.Root;
        await Show(screen, chart);
        var last = Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(Item(chart, "music")));
        chart.Folder = films;
        await Show(screen, chart);
        chart.Selected = null;
        last.Invoke();
        Assert.Equal((films, null), (chart.Folder, chart.Selected));

        // while a new scan is prepared, whose numbers mean something else
        chart.Folder = FileTree.Root;
        await Show(screen, chart);
        places.Clear();
        var other = new FileTree(@"Y:\");
        other.AddChildren(FileTree.Root, [new("only", 5, 5, 0, 0)]);
        other.Complete();
        gate.Reset();
        chart.Tree = other;
        chart.IsIncomplete = Behind(gate);
        Try("photo.jpg");
        Try("music");
        gate.Set();
        await Show(screen, chart);
        Assert.Equal((FileTree.Root, null), (chart.Folder, chart.Selected));
        Assert.Empty(places);
        Assert.Equal("only", Assert.Single(Items(chart)).Label);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Deleted_entries_are_never_shown_or_marked(Type kind)
    {
        var tree = SmallTree();
        var (films, music, photo) = (Find(tree, "films"), Find(tree, "music"), Find(tree, "photo.jpg"));
        using var gate = new ManualResetEventSlim(true);
        var chart = Create(kind, tree);
        chart.IsIncomplete = Behind(gate);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var places = new List<(int, int?)>();
        chart.PlaceChanged += (_, _) => places.Add((chart.Folder, chart.Selected));

        // the old picture stays until the new one is ready, also before the chart hears about it
        tree.Remove(music);
        Click(screen, Item(chart, "music"));
        Assert.Equal((FileTree.Root, null), (chart.Folder, chart.Selected));
        gate.Reset();
        chart.Refresh();
        Click(screen, Item(chart, "music"));
        Click(screen, Item(chart, "films"));
        Assert.Equal((FileTree.Root, null), (chart.Folder, chart.Selected));
        gate.Set();
        await Show(screen, chart);
        Assert.DoesNotContain(Items(chart), item => item.Label == "music");
        Assert.Empty(places);

        chart.Selected = photo;
        tree.Remove(photo);
        chart.Refresh();
        Assert.Null(chart.Selected);
        Assert.Equal([(FileTree.Root, null)], places);

        // out of a folder that is gone, to the nearest one that isn't
        chart.Folder = films;
        chart.Selected = Find(tree, "a.mp4");
        await Show(screen, chart);
        places.Clear();
        tree.Remove(films);
        chart.Refresh();
        Assert.Equal((FileTree.Root, null), (chart.Folder, chart.Selected));
        Assert.Equal([(FileTree.Root, null)], places);
        await Show(screen, chart);
        Assert.Equal(["notes.txt", "2 other items"], Items(chart).Select(item => item.Label));

        // what is still there stays marked, and the page isn't told anything new
        chart.Selected = Find(tree, "notes.txt");
        chart.Refresh();
        await Show(screen, chart);
        Assert.Equal(Find(tree, "notes.txt"), chart.Selected);
        Assert.Single(places);
    }

    /// <summary>What is marked can be deleted, so nothing may stay marked that the picture doesn't show.</summary>
    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task The_mark_goes_when_its_entry_leaves_the_picture(Type kind)
    {
        var tree = SmallTree();
        var (films, music, photo) = (Find(tree, "films"), Find(tree, "music"), Find(tree, "photo.jpg"));
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var places = new List<(int, int?)>();
        chart.PlaceChanged += (_, _) => places.Add((chart.Folder, chart.Selected));

        // filtered out
        chart.Selected = photo;
        chart.Filter = new EntryFilter { Text = "*.mp4" };
        await Show(screen, chart);
        Assert.Null(chart.Selected);
        Assert.Equal([(FileTree.Root, null)], places);
        Assert.StartsWith("400 B in", Details(chart));

        // marked while it is filtered out
        chart.Selected = photo;
        await Show(screen, chart);
        Assert.Null(chart.Selected);
        Assert.Equal(2, places.Count);

        // still there
        chart.Selected = films;
        chart.Filter = EntryFilter.Everything;
        await Show(screen, chart);
        Assert.Equal(films, chart.Selected);
        Assert.StartsWith("films,", Details(chart));
        Assert.Equal(2, places.Count);

        // the page only opened another folder
        chart.Folder = music;
        await Show(screen, chart);
        Assert.Null(chart.Selected);
        Assert.Equal((music, null), places[^1]);
        Assert.Equal(3, places.Count);

        // and in both orders together with a mark
        (chart.Folder, chart.Selected) = (films, Find(tree, "b.mp4"));
        await Show(screen, chart);
        Assert.StartsWith("b.mp4,", Details(chart));
        (chart.Selected, chart.Folder) = (Find(tree, "c.mp3"), music);
        await Show(screen, chart);
        Assert.StartsWith("c.mp3,", Details(chart));
        Assert.Equal(3, places.Count);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task A_marked_entry_in_the_group_is_named(Type kind)
    {
        var tree = SmallTree();
        tree.AddFlags(Find(tree, "nothing"), EntryFlags.Unreadable);
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var changes = 0;
        chart.PlaceChanged += (_, _) => changes++;

        chart.Selected = Find(tree, "tiny");
        Assert.Equal("Marked: tiny, 0 B, in the group \"2 other items\"", Details(chart));
        await Show(screen, chart);
        Assert.Equal(Find(tree, "tiny"), chart.Selected);
        chart.IsIncomplete = i => i == Find(tree, "nothing");
        chart.Selected = Find(tree, "nothing");
        await Show(screen, chart);
        Assert.Equal("Marked: nothing, unknown size, in the group \"2 other items\"", Details(chart));

        // the line comes back after something else was pointed at
        screen.Window.MouseMove(Middle(screen, Item(chart, "films")));
        Assert.StartsWith("films,", Details(chart));
        screen.Window.MouseMove(new Point(-5, -5));
        Assert.StartsWith("Marked: nothing,", Details(chart));

        // a smaller window moves an entry into the group
        chart.Selected = Find(tree, "photo.jpg");
        await Show(screen, chart);
        screen.Window.Height = 40;
        Dispatcher.UIThread.RunJobs();
        await Show(screen, chart);
        Assert.Equal((Find(tree, "photo.jpg"), Find(tree, "photo.jpg")), (chart.Selected, chart.Marked));
        Assert.StartsWith(chart is TreemapView ? "Marked: photo.jpg, 200 B, in the group \"6 other items\"" : "photo.jpg, Pictures, 200 B", Details(chart));
        Assert.Equal(0, changes);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task A_group_looks_marked_when_the_marked_entry_is_in_it(Type kind)
    {
        // 300 files are too many for places of their own
        var tree = new FileTree(@"X:\");
        tree.AddChildren(FileTree.Root, Enumerable.Range(0, 300).Select(i => new NewEntry($"file {i:000}", 1000 - i, 0, 0, 0)).ToArray());
        tree.Complete();
        var chart = Create(kind, tree);
        using var screen = new Screen(new ScrollViewer { Content = chart }, 600, 500);
        await Show(screen, chart);
        var group = Items(chart).Single(item => item.IsGroup);
        group.BringIntoView();
        screen.Window.UpdateLayout();
        var place = group.TranslatePoint(new Point(group.Bounds.Width / 2, 3), screen.Window)!.Value;
        Color Edge() => screen.Capture()[(int)place.X, (int)place.Y];
        var plain = Edge();

        chart.Selected = Find(tree, "file 299");
        Assert.NotEqual(plain, Edge());
        Assert.Equal(Find(tree, "file 299"), chart.Marked);
        chart.Selected = Find(tree, "file 000");
        Assert.Equal(plain, Edge());
    }

    /// <summary>Whatever looks marked or is named is what a deletion would take.</summary>
    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Only_one_entry_is_marked_whoever_marks_it(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        var place = Item(chart, "films").TranslatePoint(new Point(Item(chart, "films").Bounds.Width / 2, 3), screen.Window)!.Value;
        Color Films() => screen.Capture()[(int)place.X, (int)place.Y];
        var plain = Films();
        var changes = 0;
        chart.PlaceChanged += (_, _) => changes++;

        Item(chart, "films").Focus();
        Assert.NotEqual(plain, Films());
        chart.Selected = Find(tree, "photo.jpg");
        Assert.Equal((plain, true), (Films(), Item(chart, "photo.jpg").IsFocused));
        Assert.StartsWith("photo.jpg,", Details(chart));

        // in the group, which has no focus of its own then
        Item(chart, "films").Focus();
        chart.Selected = Find(tree, "tiny");
        Assert.Equal((plain, true), (Films(), chart.IsFocused));
        Assert.StartsWith("Marked: tiny,", Details(chart));
        Assert.Equal(Find(tree, "tiny"), chart.Marked);

        Items(chart).Single(item => item.IsGroup).Focus();
        Assert.Null(chart.Marked);
        Assert.StartsWith("2 other items,", Details(chart));
        chart.Selected = Find(tree, "photo.jpg");
        Assert.Equal((false, true), (Items(chart).Single(item => item.IsGroup).IsFocused, Item(chart, "photo.jpg").IsFocused));

        Item(chart, "films").Focus();
        chart.Selected = null;
        Assert.Equal((plain, true), (Films(), chart.IsFocused));
        // the user marked something four times
        Assert.Equal(4, changes);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView), false)]
    [InlineData(typeof(TreemapView), true)]
    [InlineData(typeof(PieChart), false)]
    [InlineData(typeof(PieChart), true)]
    public async Task Frame_around_the_focused_entry_has_four_sides(Type kind, bool dark)
    {
        var tree = new FileTree(@"T:\");
        // the last one is a thin strip in the map
        tree.AddChildren(FileTree.Root, [new("wide", 5000, 0, 0, 0), new("photo.jpg", 3000, 0, 0, 0), new("thin", 60, 0, 0, 0)]);
        tree.Complete();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500, dark);
        await Show(screen, chart);
        Assert.Equal(3, Items(chart).Count());
        var ink = (Color)screen.Window.FindResource(screen.Window.ActualThemeVariant, "Ink")!;
        foreach (var item in Items(chart))
        {
            item.Focus();
            var pixels = screen.Capture();
            var frame = new Rect(item.Bounds.Size).TransformToAABB(item.TransformToVisual(screen.Window)!.Value);
            // the middle of its line, which is only thinner where a tile has no room
            frame = frame.Deflate(kind == typeof(PieChart) ? 1 : Math.Min(2.5, frame.Height / 2));
            foreach (var (x, y) in new[] { (frame.X, frame.Center.Y), (frame.Right, frame.Center.Y), (frame.Center.X, frame.Y), (frame.Center.X, frame.Bottom) })
                Assert.True(Contrast.Between(ink, pixels[(int)x, (int)y]) < 1.3, $"{item.Label} has {pixels[(int)x, (int)y]} at {x}, {y} of {frame}");
        }
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Nothing_can_be_deleted_before_it_is_on_screen(Type kind)
    {
        var tree = SmallTree();
        var (films, film, photo) = (Find(tree, "films"), Find(tree, "a.mp4"), Find(tree, "photo.jpg"));
        using var gate = new ManualResetEventSlim(true);
        var chart = Create(kind, tree);
        chart.IsIncomplete = Behind(gate);
        var page = new ContentControl { Content = chart };
        using var screen = new Screen(page, 600, 500);
        await Show(screen, chart);
        chart.Selected = photo;
        Assert.Equal(photo, chart.Marked);
        var marks = new List<int?>();
        chart.PropertyChanged += (_, e) =>
        {
            if (e.Property == EntryChart.MarkedProperty)
                marks.Add(chart.Marked);
        };

        // another folder, the same one again, another filter
        gate.Reset();
        chart.Folder = films;
        Assert.Null(chart.Marked);
        chart.Selected = film;
        Assert.Equal((film, null), (chart.Selected, chart.Marked));
        gate.Set();
        await Show(screen, chart);
        Assert.StartsWith("a.mp4,", Details(chart));
        Assert.Equal([null, film], marks);
        gate.Reset();
        chart.Refresh();
        Assert.Null(chart.Marked);
        gate.Set();
        await Show(screen, chart);
        Assert.Equal(film, chart.Marked);

        // marked although the picture doesn't show it
        gate.Reset();
        chart.Selected = photo;
        Assert.Null(chart.Marked);
        gate.Set();
        await Show(screen, chart);
        Assert.Equal((null, null), (chart.Selected, chart.Marked));

        chart.Selected = film;
        Assert.Equal(film, chart.Marked);
        page.Content = null;
        Assert.Null(chart.Marked);
        Assert.Null(Content(chart));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task An_error_is_said_and_the_next_try_starts_again(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        chart.Selected = Find(tree, "films");
        var changes = 0;
        chart.PlaceChanged += (_, _) => changes++;

        var isBroken = true;
        chart.IsIncomplete = _ => isBroken && !Dispatcher.UIThread.CheckAccess() ? throw new InvalidOperationException("Out of memory.") : false;
        await Show(screen, chart);

        Assert.Equal("The files couldn't be added up. Out of memory.", Details(chart));
        Assert.Equal(Details(chart), AutomationProperties.GetName(chart));
        Assert.Empty(Items(chart));
        Assert.Null(Content(chart));
        // nothing on screen is marked any more
        Assert.Equal((null, 1), (chart.Selected, changes));

        isBroken = false;
        chart.Folder = Find(tree, "films");
        await Show(screen, chart);
        Assert.Equal(["a.mp4", "b.mp4"], Items(chart).Select(item => item.Label));

        isBroken = true;
        chart.Filter = new EntryFilter { MinSize = 1 };
        await Show(screen, chart);
        Assert.Empty(Items(chart));
        isBroken = false;
        chart.Folder = FileTree.Root;
        await Show(screen, chart);
        Assert.Equal((FileTree.Root, 4), (chart.Folder, Items(chart).Length));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Leaving_the_page_stops_the_work_and_coming_back_starts_it_again(Type kind)
    {
        var tree = SmallTree();
        using var gate = new ManualResetEventSlim(true);
        var chart = Create(kind, tree);
        chart.IsIncomplete = Behind(gate);
        var page = new ContentControl { Content = chart };
        using var screen = new Screen(page, 600, 500);
        await Show(screen, chart);
        var before = Items(chart);

        gate.Reset();
        chart.Filter = new EntryFilter { MinSize = 250 };
        page.Content = null;
        gate.Set();
        await chart.Ready;
        Assert.Equal(before, Items(chart));
        Assert.Null(Content(chart));

        // nothing starts while nobody can see it
        var asked = 0;
        chart.IsIncomplete = _ =>
        {
            Interlocked.Increment(ref asked);
            return false;
        };
        chart.Filter = new EntryFilter { MinSize = 150 };
        chart.Refresh();
        await chart.Ready;
        Assert.Equal((0, before.Length), (asked, Items(chart).Length));

        page.Content = chart;
        await Show(screen, chart);
        Assert.Equal(["films", "music", "photo.jpg"], Items(chart).Select(item => item.Label));
        Assert.True(asked > 0);
        page.Content = null;
        page.Content = chart;
        await Show(screen, chart);
        Click(screen, Item(chart, "photo.jpg"));
        Assert.Equal(Find(tree, "photo.jpg"), chart.Selected);
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Fills_the_window_after_a_change_of_size(Type kind)
    {
        var chart = Create(kind, SmallTree());
        using var screen = new Screen(chart, 900, 700);
        await Show(screen, chart);
        chart.Selected = Find(chart.Tree!, "photo.jpg");

        (screen.Window.Width, screen.Window.Height) = (400, 640);
        Dispatcher.UIThread.RunJobs();
        await Show(screen, chart);

        var places = Items(chart).Where(item => item.Size > 0).Select(item => item.Bounds).ToArray();
        Assert.All(places, place => Assert.True(new Rect(chart.Bounds.Size).Contains(place), $"{place} is outside"));
        Assert.Equal(chart.Bounds.Width, places.Max(place => place.Right), 1);
        Assert.StartsWith("photo.jpg", Details(chart));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_size_in_a_tile_is_never_cut_off(bool isIncomplete)
    {
        var chart = Create(typeof(TreemapView), await SampleDriveTree());
        chart.IsIncomplete = _ => isIncomplete;
        using var screen = new Screen(chart, 960, 600);
        var sizes = 0;
        for (var width = 960; width >= 320; width -= 40)
        {
            screen.Window.Width = width;
            Dispatcher.UIThread.RunJobs();
            await Show(screen, chart);
            foreach (var item in Items(chart))
            {
                foreach (var text in item.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Text == item.SizeText))
                {
                    sizes++;
                    Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.True(text.Bounds.Width >= text.TextLayout.WidthIncludingTrailingWhitespace - 0.5, $"{item.SizeText} at {width}");
                }
            }
        }

        Assert.True(sizes > 50, $"only {sizes} sizes");
    }

    [AvaloniaFact]
    public async Task Very_many_entries_share_a_tile_that_says_how_many_and_how_big()
    {
        var tree = new FileTree(@"X:\");
        tree.AddChildren(FileTree.Root, [.. Enumerable.Range(0, 5000).Select(i => new NewEntry($"photo {i}.jpg", 4 << 20, 0, 1, 0))]);
        tree.Complete();
        var chart = Create(typeof(TreemapView), tree);
        using var screen = new Screen(chart, 1216, 700);
        await Show(screen, chart);

        var items = Items(chart);
        // every one of them is a control, and more of them would hold up the window
        Assert.InRange(items.Length, 150, 201);
        var others = 5001 - items.Length;
        Assert.Equal($"{Texts.Number(others)} other items", items[^1].Label);
        Assert.Contains(items[^1].Label, Shown(chart));
        Assert.Contains(ByteSize.Format(others * (4L << 20)), Shown(chart));
        chart.Focus();
        Press(screen, Key.Right);
        while (!items[^1].IsFocused)
        {
            var from = items.Single(item => item.IsFocused);
            Press(screen, Key.Right);
            Assert.False(from.IsFocused, $"No key leads from {from.Label} to the others");
        }

        Assert.Equal($"{items[^1].Label}, mostly pictures, {ByteSize.Format(others * (4L << 20))}, {Texts.Percent(others / 5000.0)} of this folder", Details(chart));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task Sizes_are_only_added_up_again_when_they_can_change(Type kind)
    {
        var tree = SmallTree();
        var chart = Create(kind, tree);
        chart.Filter = new EntryFilter { MinSize = 1 };
        using var screen = new Screen(chart, 600, 500);
        await Show(screen, chart);
        async Task<bool> IsKept(Action change)
        {
            var before = Content(chart);
            change();
            Dispatcher.UIThread.RunJobs();
            await Show(screen, chart);
            return ReferenceEquals(before, Content(chart));
        }

        Assert.True(await IsKept(() => screen.Window.Width = 700));
        Assert.True(await IsKept(() => (screen.Window.Width, screen.Window.Height) = (500, 400)));
        Assert.True(await IsKept(() => chart.Folder = Find(tree, "films")));
        Assert.False(await IsKept(() => chart.Filter = new EntryFilter { MinSize = 150 }));
        Assert.Equal(["a.mp4"], Items(chart).Select(item => item.Label));
        Assert.False(await IsKept(() => chart.IsIncomplete = _ => true));
        Assert.False(await IsKept(() =>
        {
            tree.Remove(Find(tree, "a.mp4"));
            chart.Refresh();
        }));
        Assert.Empty(Items(chart));
        Assert.False(await IsKept(() => chart.Tree = SmallTree()));
    }

    [AvaloniaTheory]
    [InlineData(typeof(TreemapView))]
    [InlineData(typeof(PieChart))]
    public async Task A_folder_without_room_for_its_picture_is_not_called_empty(Type kind)
    {
        var chart = Create(kind, SmallTree());
        using var screen = new Screen(chart, 600, 500);
        foreach (var height in new[] { 200, 110, 90, 60, 40, 20, 500 })
        {
            screen.Window.Height = height;
            Dispatcher.UIThread.RunJobs();
            await Show(screen, chart);
            Assert.StartsWith(@"X:\ holds 1000 B in 6 files", AutomationProperties.GetName(chart));
            Assert.Equal(6, Items(chart).Sum(item => item.IsGroup ? int.Parse(item.Label.Split(' ')[0]) : 1));
            // the names of the colours leave before the picture does, and nothing is on top of anything else
            if (chart is not TreemapView)
                continue;
            var legend = chart.GetVisualChildren().OfType<ChartLegend>().Single();
            var lowest = Items(chart).Max(item => item.Bounds.Bottom);
            Assert.True(legend.Opacity == 0 || (lowest >= 100 && lowest <= legend.Bounds.Top), $"{height}: {lowest} and {legend.Bounds}");
            Assert.Equal(height >= 200, legend.Opacity == 1);
        }
    }

    [AvaloniaTheory]
    [InlineData(600, 500)]
    [InlineData(380, 640)]
    public async Task Slices_are_what_their_lines_say(int width, int height)
    {
        var tree = SmallTree();
        var chart = new PieChart { Tree = tree, IsIncomplete = _ => false };
        using var screen = new Screen(chart, width, height);
        await Show(screen, chart);
        var ring = chart.GetVisualChildren().OfType<Control>().Single(control => control.GetType().Name == "Ring");
        // near the outer edge, where no number is in the way
        Point At(double turn, double distance = 0.85) => ring.TranslatePoint(
            new Point(
                ring.Bounds.Width / 2 * (1 + distance * Math.Sin(turn * Math.Tau)),
                ring.Bounds.Width / 2 * (1 - distance * Math.Cos(turn * Math.Tau))),
            screen.Window)!.Value;
        var pixels = screen.Capture();

        foreach (var (turn, name, category) in new[]
        {
            (0.01, "films", FileCategory.Videos), (0.39, "films", FileCategory.Videos), (0.41, "music", FileCategory.Audio),
            (0.69, "music", FileCategory.Audio), (0.8, "photo.jpg", FileCategory.Pictures), (0.99, "notes.txt", FileCategory.Documents),
        })
        {
            var place = At(turn);
            Assert.Equal(ChartColours.Fill(chart, category), pixels[(int)place.X, (int)place.Y]);
            screen.Window.MouseMove(place);
            Assert.StartsWith(name + ",", Details(chart));
        }

        screen.Window.MouseMove(At(0, 0));
        Assert.Equal("", Details(chart));
        screen.Window.MouseMove(At(0.375));
        screen.Window.MouseMove(At(0.375, 1.3));
        Assert.Equal("", Details(chart));

        screen.Window.MouseDown(At(0.5), MouseButton.Left);
        screen.Window.MouseUp(At(0.5), MouseButton.Left);
        Assert.Equal(Find(tree, "music"), chart.Folder);
        await Show(screen, chart);
        // a single entry is a whole ring, and one of three quarters goes the long way round
        Assert.Equal(ChartColours.Fill(chart, FileCategory.Audio), screen.Capture()[(int)At(0.25).X, (int)At(0.25).Y]);
        chart.Folder = Find(tree, "films");
        await Show(screen, chart);
        Assert.Equal(ChartColours.Fill(chart, FileCategory.Videos), screen.Capture()[(int)At(0.4).X, (int)At(0.4).Y]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Categories_look_different_also_without_red_and_green(bool dark)
    {
        // Machado, Oliveira and Fernandes 2009: what is left of a colour without the red or the green cones
        double[] everything = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        double[] withoutRed = [0.152286, 1.052583, -0.204868, 0.114503, 0.786281, 0.099216, -0.003882, -0.048116, 1.051998];
        double[] withoutGreen = [0.367322, 0.860646, -0.227968, 0.280085, 0.672501, 0.047413, -0.011820, 0.042940, 0.968881];
        using var screen = new Screen(new Panel(), 100, 100, dark);
        var fills = Enum.GetValues<FileCategory>().Select(category => (Name: category, Colour: ChartColours.Fill(screen.Window, category))).ToArray();

        foreach (var (sight, least) in new[] { (everything, 0.1), (withoutRed, 0.055), (withoutGreen, 0.055) })
        {
            foreach (var a in fills)
            {
                foreach (var b in fills.Where(other => other.Name > a.Name))
                {
                    var distance = Math.Sqrt(Lab(a.Colour, sight).Zip(Lab(b.Colour, sight), (x, y) => (x - y) * (x - y)).Sum());
                    Assert.True(distance >= least, $"{a.Name} and {b.Name} are only {distance:0.000} apart");
                }
            }
        }

        // OKLab, where equal distances look equally different
        static double[] Lab(Color colour, double[] sight)
        {
            double[] light = [.. new[] { colour.R, colour.G, colour.B }.Select(Linear)];
            var (r, g, b) = (Seen(0), Seen(3), Seen(6));
            var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            return
            [
                0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s,
            ];

            static double Linear(byte channel) => channel <= 10 ? channel / 255.0 / 12.92 : Math.Pow((channel / 255.0 + 0.055) / 1.055, 2.4);

            double Seen(int row) => Math.Clamp(sight[row] * light[0] + sight[row + 1] * light[1] + sight[row + 2] * light[2], 0, 1);
        }
    }

    [AvaloniaFact]
    public void Files_of_no_other_kind_stand_out_from_a_dark_card()
    {
        using var screen = new Screen(new Panel(), 100, 100, true);
        var card = (Color)screen.Window.FindResource(screen.Window.ActualThemeVariant, "Card")!;
        Assert.InRange(Contrast.Between(ChartColours.Fill(screen.Window, FileCategory.Other), card), 3, 21);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Text_is_readable_on_every_category(bool dark)
    {
        using var screen = new Screen(new Panel(), 100, 100, dark);
        Assert.All(Enum.GetValues<FileCategory>(), category =>
        {
            var text = (Color)screen.Window.FindResource(screen.Window.ActualThemeVariant, ChartColours.Text(category))!;
            var contrast = Contrast.Between(text, ChartColours.Fill(screen.Window, category));
            Assert.True(contrast >= Contrast.Readable, $"{category} has {contrast:0.00}");
        });
    }

    /// <summary>The ends of such a slice are the same point, so its arc could be drawn in any direction.</summary>
    [AvaloniaFact]
    public async Task A_slice_too_thin_to_see_leaves_no_mark_on_the_ring()
    {
        var tree = new FileTree(@"X:\");
        tree.AddChildren(FileTree.Root, [new("film.mp4", 34_000_000, 0, 0, 0), new("a", 36, 0, 0, 0), new("b", 36, 0, 0, 0), new("c", 36, 0, 0, 0)]);
        tree.Complete();
        var chart = new PieChart { Tree = tree, IsIncomplete = _ => false };
        using var screen = new Screen(chart, 380, 640);
        await Show(screen, chart);
        var ring = chart.GetVisualChildren().OfType<Control>().Single(control => control.GetType().Name == "Ring");
        var top = ring.TranslatePoint(new Point(ring.Bounds.Width / 2, 0), screen.Window)!.Value;
        var pixels = screen.Capture();

        var colours = Enumerable.Range(-20, 41).SelectMany(x => Enumerable.Range(0, (int)ring.Bounds.Height / 8)
            .Select(y => pixels[(int)top.X + x, (int)top.Y + y])).ToHashSet();
        Assert.Contains(ChartColours.Fill(chart, FileCategory.Videos), colours);
        Assert.DoesNotContain(ChartColours.Fill(chart, FileCategory.Other), colours);
    }
}
