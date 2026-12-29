using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class BreakdownTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public BreakdownTests() => _shell = new Shell(_platform);

    private FileTree Tree => _shell.Scan!.Tree;

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public async Task Every_view_adds_up_to_the_whole_scan()
    {
        var page = await ScanAsync();
        foreach (var view in page.Views.Where(view => view.Rows is not null))
        {
            page.View = view;
            await page.Loaded;
            Assert.Equal(Tree.Size(FileTree.Root), page.Rows.Sum(row => row.Size));
            Assert.Equal(1, page.Rows.Sum(row => row.Share), 3);
            Assert.Equal(page.Rows.Single(row => row.Name == page.HighlightName).Size, page.HighlightSize);
        }
    }

    [AvaloniaFact]
    public async Task Every_card_with_partial_numbers_says_at_least_once()
    {
        // two folders of the drive are closed, so what is in them can belong to any group
        var page = await ScanAsync();
        Assert.True(page.IsIncomplete);
        Assert.StartsWith("At least ", page.Summary);
        Assert.All(page.Rows, row => Assert.StartsWith("at least ", row.SizeText));
        var overview = (OverviewPage)_shell.Tabs[1].Page;
        Assert.All(overview.Types.Concat(overview.Attributes), row => Assert.StartsWith("at least ", row.SizeText));
        _shell.Show(overview);
        using (var screen = new Screen(new MainView(_shell), 1280, 1600))
        {
            screen.Capture();
            foreach (var title in new[] { "Total found", "Hidden and system", "File types" })
            {
                var card = screen.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == title)
                    .GetVisualAncestors().OfType<Control>().First(part => part is ColourField || part.Classes.Contains("card"));
                Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text?.StartsWith("at least", StringComparison.OrdinalIgnoreCase) == true);
                Assert.All(card.GetVisualDescendants().OfType<Control>().Where(row => row.DataContext is ShareRow && AutomationProperties.GetName(row) is { Length: > 0 }),
                    row => Assert.Contains(", at least ", ControlAutomationPeer.CreatePeerForElement(row).GetName()));
            }

            // the two lines below the total are read out as one, and not a second time without it
            var spoken = screen.Window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
                .Select(ControlAutomationPeer.CreatePeerForElement).Where(peer => peer.IsContentElement()).Select(peer => peer.GetName()).ToList();
            Assert.Contains($"at least {overview.CountText}, at least {overview.OnDiskText}", spoken);
            Assert.DoesNotContain(overview.CountText, spoken);

            // these six were read to the end
            Assert.False(overview.HasPartialFolders);

            _shell.Show(page);
            screen.Capture();
            // one for the card about the largest group, one for the list
            Assert.Equal(["At least", "At least these sizes"], AtLeast(screen));
        }

        _shell.Scan!.LookAt(IndexOf("Videos"));
        page.Shown();
        await page.Loaded;
        Assert.False(page.IsIncomplete);
        using (var screen = new Screen(new MainView(_shell), 1280, 800))
        {
            screen.Capture();
            Assert.Empty(AtLeast(screen));
        }

        Assert.Equal(ByteSize.Format(Tree.Size(IndexOf("Videos"))), Assert.Single(page.Rows).SizeText);

        var whole = new FileTree(@"S:\");
        whole.AddChildren(FileTree.Root, [new("a.bin", 1000, 1000, 1, 0)]);
        whole.Complete();
        _shell.Use(SamplePlatform.Scan(whole));
        Assert.Equal("1 file in 0 folders, 1000 B on disk", ((OverviewPage)_shell.Tabs[1].Page).FoundLabel);

        static string[] AtLeast(Screen screen) => screen.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Text?.StartsWith("At least", StringComparison.Ordinal) == true
                && !text.Text.Contains(" in ")).Select(text => text.Text!).ToArray();
    }

    [AvaloniaFact]
    public async Task Unknown_sizes_never_look_like_empty_files()
    {
        var tree = new FileTree(@"S:\");
        // no size and no date: the details couldn't be read
        var first = tree.AddChildren(FileTree.Root,
        [
            new NewEntry("a.bin", 3 << 20, 3 << 20, 1, EntryFlags.None), new NewEntry("b.bin", 0, 0, 0, EntryFlags.None),
            new NewEntry("link.bin", 0, 0, 0, EntryFlags.Link), new NewEntry("empty.bin", 0, 0, 1, EntryFlags.None),
        ]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (BreakdownPage)_shell.Tabs[3].Page;
        _shell.Show(page);
        page.View = page.Views[3];
        await page.Loaded;

        Assert.Equal(("Unknown size, 2 files, unknown", "Empty, 1 file, at least 0 B, 0%", "1 GB or more, 0 files, 0 B, 0%"),
            (page.Rows[^1].Label, page.Rows[^2].Label, page.Rows[0].Label));
        using var phone = new Screen(new MainView(_shell), 360, 800);
        phone.Capture("breakdown-unknown-phone");
        phone.CheckText("unknown sizes on a phone");

        page.View = page.Views[^1];
        await page.Loaded;
        Assert.Equal(["a.bin: 3.0 MB", "b.bin: unknown size", "empty.bin: 0 B", "link.bin: unknown size"],
            page.Files.Rows.Select(row => $"{row.Name}: {row.SizeText}").Order());
        var folders = (FoldersPage)_shell.Tabs[2].Page;
        await folders.Loaded;
        Assert.Equal("unknown size", folders.Rows.Single(row => row.Name == "link.bin").SizeText);

        Assert.Equal("b.bin, unknown size. Goes to the Recycle Bin.", await QuestionFor(first + 1));
        Assert.Equal("2 files, at least 3.0 MB. Goes to the Recycle Bin.", await QuestionFor(first, first + 1));
        Assert.Equal("empty.bin, 0 B. Goes to the Recycle Bin.", await QuestionFor(first + 3));

        async Task<string> QuestionFor(params int[] items)
        {
            var deleting = DeleteFlow.RunAsync(_shell, _shell.Scan!, items);
            await Wait.UntilAsync(() => _shell.Dialog is not null);
            var text = _shell.Dialog!.Text;
            _shell.Dialog.No();
            await deleting;
            return text;
        }
    }

    [AvaloniaFact]
    public async Task Failed_load_says_so_and_the_next_one_works()
    {
        var page = await ScanAsync();
        page.View = page.Views[0] with { Rows = (_, _) => throw new InvalidOperationException("Out of luck.") };
        Assert.Equal((false, "Adding up the files"), (page.IsLoaded, page.Status));
        await page.Loaded;
        Assert.Equal((false, "The files couldn't be added up. Out of luck.", 0), (page.IsLoaded, page.Status, page.Rows.Count));
        page.View = page.Views[1];
        await page.Loaded;
        Assert.True(page.IsLoaded);
        Assert.NotEmpty(page.Rows);

        // a deletion and opening the page again both try once more, without the old error
        var works = false;
        page.View = page.Views[1] with { Rows = (tree, folder) => works ? page.Views[1].Rows!(tree, folder) : throw new InvalidOperationException("Out of luck.") };
        await page.Loaded;
        _shell.Scan!.ReportChange();
        Assert.Equal((false, "Adding up the files"), (page.IsLoaded, page.Status));
        await page.Loaded;
        Assert.StartsWith("The files couldn't be added up.", page.Status);
        works = true;
        _shell.Show(_shell.Tabs[1].Page);
        _shell.Show(page);
        await page.Loaded;
        Assert.True(page.IsLoaded);
    }

    [AvaloniaFact]
    public async Task First_opening_says_what_it_waits_for()
    {
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var page = (BreakdownPage)_shell.Tabs[3].Page;
        _shell.Show(page);
        Assert.Equal((false, "Adding up the files"), (page.IsLoaded, page.Status));
        await page.Loaded;
        Assert.True(page.IsLoaded);
    }

    [AvaloniaFact]
    public async Task Overview_recovers_from_a_failed_load()
    {
        await ScanAsync();
        var overview = (OverviewPage)_shell.Tabs[1].Page;
        await overview.Loaded;
        var types = overview.Types;
        // names that can't be read make every load fail
        var names = (List<byte[]>)typeof(FileTree).GetField("_names", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Tree)!;
        var good = names[0];
        names[0] = [];
        _shell.Scan!.ReportChange();
        Assert.True(overview.IsLoaded);
        await overview.Loaded;
        Assert.Equal((false, 0), (overview.IsLoaded, overview.Types.Count));
        Assert.StartsWith("The files couldn't be added up.", overview.Status);

        names[0] = good;
        _shell.Scan.ReportChange();
        Assert.Equal("Adding up the files", overview.Status);
        await overview.Loaded;
        Assert.True(overview.IsLoaded);
        Assert.Equal(types, overview.Types);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Older_load_that_ends_last_is_never_shown(bool fails)
    {
        using var gate = new ManualResetEventSlim();
        var (load, shown) = (new LastLoad(), new List<string>());
        var older = load.RunAsync(_ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return fails ? throw new InvalidOperationException("Too late.") : "older";
        }, shown.Add, e => shown.Add(e.Message));
        await load.RunAsync(_ => "newer", shown.Add, e => shown.Add(e.Message));
        gate.Set();
        await older;
        Assert.Equal(["newer"], shown);
    }

    [AvaloniaTheory]
    [InlineData(360, false)]
    [InlineData(360, true)]
    [InlineData(1280, false)]
    public async Task Long_names_are_shortened_before_they_reach_the_size(int width, bool dark)
    {
        const string name = "Family pictures and videos from the summer holidays, sorted by year";
        var tree = new FileTree(@"S:\");
        var first = tree.AddChildren(FileTree.Root, [new NewEntry(name, 0, 0, 1, EntryFlags.Folder), new NewEntry("Closed", 0, 0, 1, EntryFlags.Folder)]);
        tree.AddChildren(first, [new NewEntry("a.mp4", 700L << 30, 700L << 30, 1, EntryFlags.None)]);
        tree.AddChildren(first + 1, [new NewEntry("Inside", 0, 0, 1, EntryFlags.Folder | EntryFlags.Unreadable)]);
        tree.Complete();
        _shell.Use(new OpenScan(new ScanResult
        {
            Tree = tree, Mode = AccessMode.Full, Issues = [], HasSizeOnDisk = true, FoundOnDisk = 0,
            StartedAt = DateTimeOffset.Now, Duration = TimeSpan.Zero,
        }, name));
        var overview = (OverviewPage)_shell.Tabs[1].Page;
        await overview.Loaded;
        Assert.Equal("Some sizes are unknown.", overview.IssueText);
        using var screen = new Screen(new MainView(_shell), width, 800, dark);
        screen.Capture();
        screen.Window.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
        var shot = $"long-name-{width}{(dark ? "-dark" : "")}";
        screen.Capture(shot);
        var row = screen.Window.GetVisualDescendants().OfType<ContentPresenter>().First(item => item.Content is ShareRow { Name: name });
        var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
        var size = texts.Single(text => text.Text!.EndsWith("GB"));
        Assert.Equal("700.0 GB", size.Text);
        Assert.True(Right(texts.Single(text => text.Text == name)) < Left(size));
        Assert.Equal(width == 360, texts.Single(text => text.Text == name).TextLayout.TextLines[0].HasCollapsed);

        // the button next to a long title stays on the screen as well
        _shell.Scan!.LookAt(first);
        _shell.Show(_shell.Tabs[3].Page);
        screen.Capture(shot + "-breakdown");
        var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Content is "Show everything");
        Assert.True(Right(button) <= width - 16);

        double Left(Control control) => control.TranslatePoint(default, screen.Window)!.Value.X;

        double Right(Control control) => Left(control) + control.Bounds.Width;
    }

    [AvaloniaTheory]
    [InlineData(640)]
    [InlineData(760)]
    public async Task Buttons_are_beside_the_largest_files_on_a_sideways_phone(int width)
    {
        var page = await ScanAsync();
        page.View = page.Views[^1];
        await page.Loaded;
        using var screen = new Screen(new MainView(_shell), width, 360);
        screen.Capture($"breakdown-files-{width}");
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete", IsEffectivelyVisible: true });
        Assert.True(Corner(button).X >= Corner(list).X + list.Bounds.Width);
        Assert.InRange(Corner(button).Y, Corner(list).Y, Corner(list).Y + list.Bounds.Height);

        Point Corner(Control control) => control.TranslatePoint(default, screen.Window)!.Value;
    }

    [AvaloniaFact]
    public async Task Buttons_under_the_largest_files_share_a_line_on_a_small_phone()
    {
        var page = await ScanAsync();
        page.View = page.Views[^1];
        await page.Loaded;
        using var screen = new Screen(new MainView(_shell), 360, 740);
        screen.Capture();
        screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible).SelectAll();
        screen.Settle();
        Assert.Single(screen.Window.GetVisualDescendants().OfType<Button>()
            .Where(button => button is { Name: "Show" or "Delete", IsEffectivelyVisible: true })
            .Select(button => button.TranslatePoint(default, screen.Window)!.Value.Y).Distinct());
    }

    [AvaloniaFact]
    public async Task Largest_files_are_sorted_and_stay_in_step_with_deletions()
    {
        var page = await ScanAsync();
        page.View = page.Views[^1];
        await page.Loaded;
        Assert.True(page.ShowsFiles);
        Assert.Equal(1000, page.Files.Rows.Count);
        var sizes = page.Files.Rows.Select(row => Tree.Size(row.Index)).ToList();
        Assert.Equal(sizes.OrderDescending(), sizes);
        Assert.Equal("Protected", Assert.Single(page.Files.Rows[0].Badges).Text);
        Assert.Equal(sizes.Sum(), page.HighlightSize);

        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        // once with the button, once with the key
        foreach (var useKey in new[] { false, true })
        {
            var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
            var video = page.Files.Rows.First(row => row.Name.StartsWith("Videos"));
            list.SelectedItem = video;
            screen.Settle();
            var row = list.ContainerFromItem(video)!;
            row.Focus();
            screen.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.Shift);
            Assert.Equal(1, page.Files.SelectedCount);
            // takes the mark away and sets it again, but never opens the folder
            screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.Equal(0, page.Files.SelectedCount);
            screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.Equal(1, page.Files.SelectedCount);
            Assert.True(_shell.IsFree);
            Assert.Same(page, _shell.Page);

            if (useKey)
            {
                screen.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            }
            else
            {
                var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete", IsEffectivelyVisible: true });
                Click(screen, button.TranslatePoint(new Point(20, 20), screen.Window)!.Value);
            }

            await Wait.UntilAsync(() => _shell.Dialog is { IsUnlocked: true });
            Assert.Contains(Tree.FullPath(video.Index), _shell.Dialog!.Items);
            _shell.Dialog!.Yes();
            await Wait.UntilAsync(() => _shell.IsFree);
            await page.Loaded;
            screen.Settle();

            Assert.DoesNotContain(page.Files.Rows, other => other.Index == video.Index);
            Assert.Equal((1000, 0), (page.Files.Rows.Count, page.Files.SelectedCount));
        }
    }

    [AvaloniaFact]
    public async Task Page_follows_the_folder_and_the_last_choice_wins()
    {
        var page = await ScanAsync();
        _shell.Show(_shell.Tabs[1].Page);
        _shell.Scan!.LookAt(IndexOf("Videos"));
        _shell.Show(page);
        await page.Loaded;
        Assert.Equal(("Videos", @"S:\Videos", true), (page.Title, page.Path, page.IsInsideFolder));
        Assert.Equal("Videos", Assert.Single(page.Rows).Name);

        // the first load ends last, and must not replace the second
        using var gate = new ManualResetEventSlim();
        page.View = page.Views[2] with
        {
            Rows = (tree, folder) =>
            {
                gate.Wait(TimeSpan.FromSeconds(30));
                return [new BreakdownRow("Late", 1, 1, 1)];
            },
        };
        // nothing of the view before stays next to the new title
        Assert.Equal((false, 0), (page.IsLoaded, page.Rows.Count));
        var first = page.Loaded;
        page.View = page.Views[1];
        await page.Loaded;
        gate.Set();
        await first;
        Assert.True(page.IsLoaded);
        Assert.Contains(page.Rows, row => row.Name == ".mp4");
        Assert.DoesNotContain(page.Rows, row => row.Name == "Late");

        page.ShowEverything();
        Assert.Equal((false, 0, false), (page.IsLoaded, page.Rows.Count, page.IsInsideFolder));
        await page.Loaded;
        Assert.Contains(page.Rows, row => row.Name == ".flac");
    }

    [AvaloniaFact]
    public async Task Enter_shows_a_file_in_its_folder()
    {
        var page = await ScanAsync();
        page.View = page.Views[^1];
        await page.Loaded;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        var row = page.Files.Rows[5];
        list.SelectedIndex = 5;
        Assert.Equal((true, $"Delete {row.Name}", "Delete 1"), (page.Files.HasOneSelected, page.Files.DeleteText, page.Files.ShortDeleteText));
        // the count is the same for another row, but not the name
        list.SelectedIndex = 6;
        Assert.Equal($"Delete {page.Files.Rows[6].Name}", page.Files.DeleteText);
        list.Selection.Select(5);
        Assert.Equal("Delete 2 files", page.Files.DeleteText);
        list.SelectedIndex = 5;
        // marking alone doesn't change what the page is about
        Assert.Equal(FileTree.Root, _shell.Scan!.Folder);

        list.ContainerFromIndex(5)!.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.IsType<FoldersPage>(_shell.Page);
        Assert.Equal((Tree.Parent(row.Index), row.Index), (_shell.Scan!.Folder, _shell.Scan.Selected));
        _shell.Scan.LookAt(FileTree.Root);
        _shell.Show(page);
        screen.Settle();
        Assert.False(page.Files.HasSelection);
    }

    [AvaloniaFact]
    public async Task Double_click_counts_on_a_row_but_not_on_the_scroll_bar()
    {
        var page = await ScanAsync();
        page.View = page.Views[^1];
        await page.Loaded;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        list.SelectedIndex = 2;

        DoubleClick(list.TranslatePoint(new Point(list.Bounds.Width - 3, list.Bounds.Height - 30), screen.Window)!.Value);
        Assert.Same(page, _shell.Page);
        Assert.Equal(1, page.Files.SelectedCount);

        // two clicks on the edge of a box mark and unmark that row, and never open the other one that is marked
        var other = list.ContainerFromIndex(list.GetVisualDescendants().OfType<ListBoxItem>().Select(list.IndexFromContainer).Order().ElementAt(3))!;
        screen.Window.MouseMove(screen.PointIn(other));
        screen.Settle();
        var box = other.GetVisualDescendants().OfType<CheckBox>().Single();
        foreach (var y in new[] { box.Bounds.Height / 2, box.Bounds.Height - 4 })
        {
            DoubleClick(box.TranslatePoint(new Point(box.Bounds.Width / 2, y), screen.Window)!.Value);
            Assert.Same(page, _shell.Page);
            Assert.Equal([2], list.Selection.SelectedIndexes);
        }

        DoubleClick(other.TranslatePoint(new Point(200, 10), screen.Window)!.Value);
        Assert.IsType<FoldersPage>(_shell.Page);

        void DoubleClick(Point at)
        {
            Click(screen, at);
            Click(screen, at);
            screen.Settle();
        }
    }

    private static void Click(Screen screen, Point at)
    {
        screen.Window.MouseDown(at, MouseButton.Left);
        screen.Window.MouseUp(at, MouseButton.Left);
    }

    private int IndexOf(string name) => Enumerable.Range(1, Tree.Children(FileTree.Root).Count).Single(index => Tree.Name(index) == name);

    private async Task<BreakdownPage> ScanAsync()
    {
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var page = Assert.IsType<BreakdownPage>(_shell.Tabs[3].Page);
        _shell.Show(page);
        await page.Loaded;
        return page;
    }
}
