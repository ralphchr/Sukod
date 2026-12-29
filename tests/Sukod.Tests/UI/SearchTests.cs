using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class SearchTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public SearchTests() => _shell = new Shell(_platform);

    private FileTree Tree => _shell.Scan!.Tree;

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public async Task Every_group_of_the_breakdown_page_can_be_found()
    {
        var search = await ScanAsync();
        search.Kind = SearchPage.Kinds[1];
        await Check(TreeQueries.BySize(Tree, EntryFilter.Everything), SearchPage.Sizes, choice => search.Size = choice);
        await Check(TreeQueries.ByAge(Tree, EntryFilter.Everything, DateTime.UtcNow), SearchPage.Dates, choice => search.Date = choice);
        // a mark counts for everything inside a folder that has it
        var marks = TreeQueries.ByAttribute(Tree).Where(row => row.Label != "Links")
            .Select(row => row with { Label = row.Label == "Cloud only" ? "Online only" : $"{row.Label} only" }).ToList();
        await Check(marks, SearchPage.Marks, choice => search.Mark = choice);
        Assert.Contains(marks, row => row.Label == "Hidden only" && row.Files > Enumerable.Range(1, Tree.Count - 1)
            .Count(index => !Tree.IsFolder(index) && Tree.Has(index, EntryFlags.Hidden)));
        await Check(TreeQueries.ByCategory(Tree, EntryFilter.Everything), SearchPage.Kinds, choice => search.Kind = choice);

        async Task Check(IReadOnlyList<BreakdownRow> rows, IReadOnlyList<SearchChoice> choices, Action<SearchChoice> choose)
        {
            foreach (var row in rows)
            {
                choose(choices.Single(choice => choice.Name == row.Label));
                await search.Loaded;
                Assert.Equal((row.Label, row.Files), (row.Label, search.Files.Rows.Count));
            }

            choose(choices[0]);
        }
    }

    [AvaloniaFact]
    public async Task Groups_of_the_breakdown_page_open_their_files()
    {
        await ScanAsync();
        var page = (BreakdownPage)_shell.Tabs[3].Page;
        var archives = Enumerable.Range(1, Tree.Count - 1).Single(index => Tree.Name(index) == "Archives");
        _shell.Scan!.LookAt(archives);
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        foreach (var view in page.Views.Where(view => view.Find is not null))
        {
            page.View = view;
            await page.Loaded;
            screen.Capture();
            var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list is { Name: "GroupList" });
            Assert.False(page.CanShowFiles);
            list.SelectedItem = page.Rows.First(row => row.Size > 0);
            var expected = $"{page.Group!.Details} with {page.Group.SizeText}";
            screen.Settle();
            list.ContainerFromItem(page.Group)!.Focus();
            screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            var search = Assert.IsType<SearchPage>(_shell.Page);
            await search.Loaded;
            Assert.Equal((expected, "In Archives"), (search.Summary, search.Place.Name));
            _shell.Back();
            Assert.Same(page, _shell.Page);
            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Every_extension_finds_exactly_its_own_files()
    {
        var tree = new FileTree(@"S:\");
        string[] names = ["app.config", "WEB.CONFIG", ".config", "README", "notes.", "1. a title", "a.config.txt", "photo.jpg"];
        tree.AddChildren(FileTree.Root, [.. names.Select(name => new NewEntry(name, 10, 10, 1, EntryFlags.None)), new NewEntry("folder", 0, 0, 1, EntryFlags.Folder)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (BreakdownPage)_shell.Tabs[3].Page;
        page.View = page.Views.Single(view => view.Name == "Extensions");
        page.Shown();
        await page.Loaded;

        var found = new Dictionary<string, string[]>();
        foreach (var row in page.Rows)
        {
            page.Group = row;
            page.ShowFiles();
            await _shell.Search!.Loaded;
            found[row.Name] = [.. _shell.Search.Files.Rows.Select(file => file.Name).Order(StringComparer.Ordinal)];
        }

        Assert.Equal(4, found.Count);
        Assert.Equal(["WEB.CONFIG", "app.config"], found[".config"]);
        Assert.Equal([".config", "1. a title", "README", "notes."], found["No extension"]);
        Assert.Equal(["a.config.txt"], found[".txt"]);
        Assert.Equal(["photo.jpg"], found[".jpg"]);
    }

    [AvaloniaFact]
    public async Task Filters_add_up_and_are_named_in_the_result()
    {
        var search = await ScanAsync();
        Assert.Equal((false, "", 0), (search.IsActive, search.Note, search.Files.Rows.Count));
        Assert.StartsWith("Type part of a name", search.Summary);

        search.Text = "*.mp4";
        search.Mark = SearchPage.Marks.Single(mark => mark.Name == "Online only");
        await search.Loaded;
        var expected = Enumerable.Range(1, Tree.Count - 1).Where(index => Tree.Name(index).EndsWith(".mp4") && Tree.Has(index, EntryFlags.CloudOnly)).ToList();
        Assert.Equal(expected.Order(), search.Files.Rows.Select(row => row.Index).Order());
        Assert.Equal($"At least {Texts.Files(expected.Count)} with {ByteSize.Format(expected.Sum(Tree.Size))}", search.Summary);
        Assert.Equal("Not everything could be read, so there can be more.", search.Note);
        var sizes = search.Files.Rows.Select(row => Tree.Size(row.Index)).ToList();
        Assert.Equal(sizes.OrderDescending(), sizes);

        search.Size = SearchPage.Sizes[1];
        Assert.EndsWith("more. Files and folders with an unknown size may be left out.", search.Note);
        search.Size = SearchPage.Sizes[2];
        Assert.EndsWith("more. Files and folders with an unknown size are left out.", search.Note);
        search.Mark = SearchPage.Marks.Single(mark => mark.Name == "Hidden only");
        Assert.StartsWith("Everything inside a hidden folder counts as hidden. Not everything", search.Note);
        search.Date = SearchPage.Dates[1];
        Assert.EndsWith("more. Files and folders with an unknown size or date are left out.", search.Note);
        search.Size = SearchPage.Sizes[0];
        Assert.EndsWith("more. Files and folders with an unknown date are left out.", search.Note);
        search.ClearFilters();
        search.Text = "part 1";
        search.Kind = SearchPage.Kinds[2];
        await search.Loaded;
        Assert.All(search.Files.Rows, row => Assert.True(Tree.IsFolder(row.Index)));
        Assert.Equal($"At least {Texts.Folders(search.Files.Rows.Count)}", search.Summary);

        // files without a date come last, whichever way the dates are sorted
        search.ClearFilters();
        search.Text = "e";
        foreach (var (name, last) in new[] { ("Oldest first", 1), ("Newest first", -1) })
        {
            search.Order = SearchPage.Orders.Single(order => order.Name == name);
            await search.Loaded;
            var dates = search.Files.Rows.Select(row => Tree.Modified(row.Index)).ToList();
            Assert.Contains(null, dates);
            var known = dates.TakeWhile(date => date is not null).ToList();
            Assert.All(dates.Skip(known.Count), date => Assert.Null(date));
            Assert.Equal(known.OrderBy(date => date!.Value.Ticks * last), known);
        }

        search.Text = "nothing has this name";
        await search.Loaded;
        Assert.Equal(("Nothing found", 0), (search.Summary, search.Files.Rows.Count));
    }

    [AvaloniaFact]
    public async Task Folders_that_were_not_fully_read_have_an_unknown_size()
    {
        const EntryFlags Folder = EntryFlags.Folder;
        var tree = new FileTree(@"S:\");
        var first = tree.AddChildren(FileTree.Root, [new("Closed", 0, 0, 1, Folder | EntryFlags.Unreadable), new("Partly", 0, 0, 1, Folder),
            new("Large", 0, 0, 1, Folder), new("Nothing", 0, 0, 1, Folder), new("Undated", 0, 0, 0, Folder)]);
        tree.AddChildren(first + 1, [new("small.txt", 5 << 20, 5 << 20, 1, 0), new("Locked", 0, 0, 1, Folder | EntryFlags.Unreadable)]);
        tree.AddChildren(first + 2, [new("film.mp4", 2L << 30, 2L << 30, 1, 0), new("Private", 0, 0, 1, Folder | EntryFlags.Unreadable)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        _shell.OpenSearch();
        var search = Assert.IsType<SearchPage>(_shell.Page);
        search.Kind = SearchPage.Kinds[2];

        Assert.Equal("Nothing, Undated", await Find("Empty"));
        Assert.Equal("", await Find("1 MB to 10 MB"));
        // more than enough for this limit, whatever else is inside
        Assert.Equal("Large", await Find("1 GB or more"));
        Assert.Equal("Closed, Large, Locked, Partly, Private", await Find("Unknown size"));
        search.Size = SearchPage.Sizes[0];
        search.Date = SearchPage.Dates.Single(date => date.Name == "Older than 2 years");
        await search.Loaded;
        Assert.DoesNotContain(search.Files.Rows, row => row.Name == "Undated");

        // the rule for dates has nothing to do with what could be read
        var whole = new FileTree(@"S:\");
        whole.AddChildren(FileTree.Root, [new("a.txt", 1, 1, 0, 0)]);
        whole.Complete();
        _shell.Use(SamplePlatform.Scan(whole));
        _shell.Search!.Size = SearchPage.Sizes[1];
        Assert.Equal("", _shell.Search.Note);
        _shell.Search.Date = SearchPage.Dates[1];
        Assert.Equal("Files and folders with an unknown date are left out.", _shell.Search.Note);
        await _shell.Search.Loaded;

        async Task<string> Find(string size)
        {
            search.Size = SearchPage.Sizes.Single(choice => choice.Name == size);
            await search.Loaded;
            return string.Join(", ", search.Files.Rows.Select(row => row.Name).Order());
        }
    }

    [AvaloniaFact]
    public async Task Marked_results_are_deleted_and_marks_never_outlive_their_rows()
    {
        var search = await ScanAsync();
        search.Text = "archives 0";
        await search.Loaded;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        list.Selection.SelectRange(0, 2);
        Assert.Equal("Delete 3 files", search.Files.DeleteText);

        search.Kind = SearchPage.Kinds[1];
        await search.Loaded;
        screen.Settle();
        Assert.Equal((0, 0, false, "Delete"), (list.Selection.Count, search.Files.SelectedCount, search.Files.HasSelection, search.Files.DeleteText));

        list.Selection.SelectRange(1, 2);
        var before = search.Files.Rows.Select(row => row.Index).ToList();
        var marked = before[1..3];
        list.ContainerFromIndex(1)!.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        await Wait.UntilAsync(() => _shell.Dialog is { IsUnlocked: true });
        Assert.Equal("Delete 2 files?", _shell.Dialog!.Title);
        _shell.Dialog.Yes();
        await Wait.UntilAsync(() => _shell.IsFree);
        await search.Loaded;
        screen.Settle();
        Assert.StartsWith("2 files deleted.", _shell.Notice!.Text);
        Assert.All(marked, index => Assert.True(Tree.Has(index, EntryFlags.Removed)));
        Assert.Equal(before.Except(marked), search.Files.Rows.Select(row => row.Index));
        Assert.Equal((0, 0), (list.Selection.Count, search.Files.SelectedCount));
        Assert.StartsWith($"At least {Texts.Files(before.Count - 2)}", search.Summary);
    }

    [AvaloniaFact]
    public async Task Failed_search_says_so_and_the_next_visit_tries_again()
    {
        var search = await ScanAsync();
        search.Text = "archives 0";
        await search.Loaded;
        var works = false;
        search.Size = new SearchChoice("Broken", Keep: (_, _) => works ? true : throw new InvalidOperationException("Out of luck."));
        await search.Loaded;
        Assert.Equal(("The search didn't work. Out of luck.", 0, false), (search.Summary, search.Files.Rows.Count, search.HasResult));

        works = true;
        _shell.Back();
        _shell.OpenSearch();
        await search.Loaded;
        Assert.True(search.HasResult);
        Assert.StartsWith("At least", search.Summary);
    }

    [AvaloniaFact]
    public async Task Name_box_has_the_focus_only_when_the_user_is_about_to_type()
    {
        var search = await ScanAsync();
        _shell.Back();
        var screen = new Screen(new MainView(_shell), 412, 915);
        screen.Settle();
        _shell.OpenSearch();
        Assert.True(IsTyping());

        // the results stay visible when the phone is turned and when the user comes back to them
        search.Text = "music";
        await search.Loaded;
        screen.Dispose();
        screen = new Screen(new MainView(_shell), 915, 412);
        Assert.False(IsTyping());
        _shell.Back();
        _shell.OpenSearch();
        Assert.False(IsTyping());
        var breakdown = (BreakdownPage)_shell.Tabs[3].Page;
        _shell.Show(breakdown);
        await breakdown.Loaded;
        breakdown.Group = breakdown.Rows[0];
        breakdown.ShowFiles();
        Assert.Same(search, _shell.Page);
        Assert.False(IsTyping());

        // this needs a real keyboard, so nothing can cover the results
        screen.Window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(IsTyping());
        screen.Dispose();

        bool IsTyping()
        {
            screen.Settle();
            screen.Settle();
            return screen.Window.FocusManager.GetFocusedElement() is TextBox;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_fits_on_a_small_phone(bool dark)
    {
        var search = await ScanAsync();
        _shell.Back();
        using var screen = new Screen(new MainView(_shell), 360, 700, dark);
        screen.Settle();
        _shell.OpenSearch();
        screen.Settle();
        // the text cursor would count as a background
        screen.Window.FocusManager.Focus(null);
        Capture("empty");
        search.Text = "part";
        await search.Loaded;
        Capture("results");
        search.Size = SearchPage.Sizes.Single(size => size.Name == "100 MB to 1 GB");
        await search.Loaded;
        Assert.EndsWith("left out.", search.Note);
        Capture("size-limit");
        search.Text = "summer";
        await search.Loaded;
        Capture("nothing");
        search.Mark = SearchPage.Marks.Single(mark => mark.Name == "Protected only");
        search.Text = "*.mp?";
        await search.Loaded;
        Assert.True(search.ShowsHint);
        Capture("pattern");

        void Capture(string name)
        {
            name = $"search-360-{name}{(dark ? "-dark" : "")}";
            screen.Capture(name);
            screen.CheckFits("bar");
            screen.CheckText(name);
            screen.CheckNames(name);
            screen.CheckRings(name);
        }
    }

    [AvaloniaTheory]
    [InlineData(360, false)]
    [InlineData(360, true)]
    [InlineData(412, false)]
    public async Task Filters_on_a_phone_are_one_row_that_starts_with_those_in_use(int width, bool dark)
    {
        var search = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), width, 740, dark);
        screen.Capture();
        var row = screen.Window.GetVisualDescendants().OfType<FilterPanel>().Single();
        Assert.Equal(["Type", "Size", "Last change", "Hidden and system files", "Order"], InOrder());
        // the next one is cut off by the edge of the screen, so that everybody sees that there is more
        Assert.Contains(Filters(), filter => At(filter).Left < width && At(filter).Right > width);

        search.Mark = SearchPage.Marks.Single(mark => mark.Name == "Hidden only");
        search.Date = SearchPage.Dates.Single(date => date.Name == "Last 30 days");
        await search.Loaded;
        screen.Capture($"search-filters-{width}{(dark ? "-dark" : "")}");
        string[] expected = ["Last change", "Hidden and system files", "", "Type", "Size", "Order"];
        Assert.Equal(expected, InOrder());
        Assert.Single(Filters().Select(filter => At(filter).Top).Distinct());
        Assert.Equal(16, At(Filters()[0]).Left);

        // the Tab key and a screen reader get to each one, with room for the ring around it
        screen.Window.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        foreach (var filter in Filters())
        {
            Press(PhysicalKey.Tab);
            Assert.Same(filter, screen.Window.FocusManager.GetFocusedElement());
            CheckIsOnScreen(filter);
        }

        foreach (var filter in Filters())
        {
            ControlAutomationPeer.CreatePeerForElement(filter).BringIntoView();
            screen.Settle();
            CheckIsOnScreen(filter);
        }

        // one that is chosen moves to the others in use, and the keyboard stays with it
        var last = Filters()[^2];
        Assert.Equal("Size", AutomationProperties.GetName(last));
        last.Focus(NavigationMethod.Tab);
        Press(PhysicalKey.ArrowDown);
        await search.Loaded;
        screen.Settle();
        Assert.Equal(["Size", "Last change", "Hidden and system files", "", "Type", "Order"], InOrder());
        Assert.Same(last, screen.Window.FocusManager.GetFocusedElement());
        CheckIsOnScreen(last);

        // also when those in use need more room than there is
        var third = Filters()[2];
        third.Focus(NavigationMethod.Tab);
        Press(PhysicalKey.ArrowDown);
        await search.Loaded;
        screen.Settle();
        Assert.Equal("System only", search.Mark.Name);
        Assert.Same(third, Filters()[2]);
        CheckIsOnScreen(third);

        // the wheel of a mouse, and nothing in use starts at the beginning again
        var place = At(third).Center;
        for (var i = 0; i < 20; i++)
            screen.Window.MouseWheel(place, new Vector(0, -1));
        screen.Settle();
        CheckIsOnScreen(Filters()[^1]);
        Filters().OfType<Button>().Single().Focus();
        Press(PhysicalKey.Enter);
        await search.Loaded;
        screen.Settle();
        Assert.Equal(["Type", "Size", "Last change", "Hidden and system files", "Order"], InOrder());
        CheckIsOnScreen(Filters()[0]);

        // beside the results of a phone held sideways there is room for more rows
        screen.Window.Width = 740;
        screen.Window.Height = 360;
        screen.Capture("search-filters-low");
        Assert.True(Filters().Select(filter => At(filter).Top).Distinct().Count() > 1);
        Assert.All(Filters(), filter => Assert.InRange(At(filter).Right, 0, 312 + 24));

        List<Control> Filters() => [.. row.Children.Where(filter => filter.IsVisible).OrderBy(filter => At(filter).Top).ThenBy(filter => At(filter).Left)];

        IEnumerable<string> InOrder() => Filters().Select(filter => AutomationProperties.GetName(filter) ?? "");

        Rect At(Control control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(screen.Window)!.Value);

        void CheckIsOnScreen(Control filter) => Assert.True(new Rect(screen.Window.ClientSize).Contains(At(filter).Inflate(4)), $"{At(filter)} is not on the screen");

        void Press(PhysicalKey key)
        {
            screen.Window.KeyPressQwerty(key, RawInputModifiers.None);
            screen.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Last_text_wins_however_long_the_searches_take()
    {
        var search = await ScanAsync();
        var all = new List<Task>();
        foreach (var text in new[] { "a", "ar", "arc", "archives 00" })
        {
            search.Text = text;
            all.Add(search.Loaded);
        }

        all.Reverse();
        await Task.WhenAll(all);
        Assert.NotEmpty(search.Files.Rows);
        Assert.All(search.Files.Rows, row => Assert.StartsWith("Archives 00", row.Name));
        Assert.StartsWith($"At least {Texts.Files(search.Files.Rows.Count)}", search.Summary);

    }

    [AvaloniaFact]
    public async Task Search_can_stay_inside_the_open_folder()
    {
        var search = await ScanAsync();
        Assert.False(search.HasPlaces);
        var music = Enumerable.Range(1, Tree.Count - 1).Single(index => Tree.Name(index) == "Music");
        _shell.Scan!.LookAt(music);
        _shell.Back();
        _shell.OpenSearch();
        Assert.Equal(["Everywhere", "In Music"], search.Places.Select(place => place.Name));
        search.Place = search.Places[1];
        await search.Loaded;
        Assert.Equal(Tree.FileCount(music) + Tree.FolderCount(music), search.Files.Rows.Count);

        // the place stays when the pages look at something else
        search.Files.ShowInFolders(search.Files.Rows.First(row => Tree.Parent(row.Index) != music));
        _shell.OpenSearch();
        Assert.Equal(("In Music", 3), (search.Place.Name, search.Places.Count));

        // until it is deleted
        Tree.Remove(music);
        _shell.Scan.ReportChange();
        await search.Loaded;
        Assert.Equal((false, false), (search.IsInsideFolder, search.IsActive));
    }

    [AvaloniaFact]
    public async Task New_view_shows_the_page_that_was_open()
    {
        // Android can throw the view away at any time, for example when the screen is turned
        var search = await ScanAsync();
        search.Text = "music";
        for (var i = 0; i < 2; i++)
        {
            using var screen = new Screen(new MainView(_shell), 412, 915);
            screen.Capture();
            Assert.Same(search, _shell.Page);
            Assert.Equal("Overview", _shell.CurrentTab!.Name);
            var tabs = screen.Window.GetVisualDescendants().OfType<TabStrip>().First();
            Assert.Null(tabs.SelectedItem);
        }

        using var last = new Screen(new MainView(_shell), 412, 915);
        last.Capture();
        // the tab the search was opened from works like every other one
        var strip = last.Window.GetVisualDescendants().OfType<TabStrip>().First();
        strip.SelectedIndex = 1;
        Assert.IsType<OverviewPage>(_shell.Page);
        strip.SelectedIndex = 2;
        Assert.IsType<FoldersPage>(_shell.Page);
        _shell.OpenSettings();
        Assert.Null(strip.SelectedItem);
        _shell.Back();
        Assert.Same(_shell.CurrentTab, strip.SelectedItem);
    }

    [AvaloniaFact]
    public async Task Everything_works_with_the_keyboard()
    {
        await ScanAsync();
        _shell.Back();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        Press(PhysicalKey.F, RawInputModifiers.Control);
        var search = Assert.IsType<SearchPage>(_shell.Page);
        screen.Capture();
        Assert.IsType<TextBox>(screen.Window.FocusManager.GetFocusedElement());
        Assert.Equal("Limited, limited", $"{_shell.AccessText}, {(_shell.IsIncomplete ? "limited" : "")}");

        screen.Window.KeyTextInput("music part 1");
        await search.Loaded;
        Assert.Equal("music part 1", search.Text);
        Tab("Type");
        Press(PhysicalKey.ArrowDown);
        Assert.Equal("Files", search.Kind.Name);
        Press(PhysicalKey.Enter);
        Press(PhysicalKey.Escape);
        Assert.Same(search, _shell.Page);
        await search.Loaded;
        screen.Settle();

        Tab("Files");
        Press(PhysicalKey.ArrowDown);
        var row = Assert.IsType<FileRow>(Assert.IsType<ListBoxItem>(screen.Window.FocusManager.GetFocusedElement()).DataContext);
        Press(PhysicalKey.Enter);
        Assert.IsType<FoldersPage>(_shell.Page);
        Assert.Equal(row.Index, _shell.Scan!.Selected);

        // back in the search nothing is lost
        Press(PhysicalKey.F, RawInputModifiers.Control);
        screen.Capture();
        Assert.Equal(("music part 1", "Files"), (screen.Window.GetVisualDescendants().OfType<TextBox>().Single().Text,
            screen.Window.GetVisualDescendants().OfType<ComboBox>().ElementAt(1).SelectedItem?.ToString()));
        Press(PhysicalKey.Escape);
        Assert.IsType<FoldersPage>(_shell.Page);

        void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            screen.Window.KeyPressQwerty(key, modifiers);
            screen.Window.KeyReleaseQwerty(key, modifiers);
            screen.Settle();
        }

        void Tab(string name)
        {
            for (var i = 0; i < 20; i++)
            {
                Press(PhysicalKey.Tab);
                var focused = (Control)screen.Window.FocusManager.GetFocusedElement()!;
                if (focused.GetSelfAndVisualAncestors().OfType<Control>().Any(control => Avalonia.Automation.AutomationProperties.GetName(control) == name))
                    return;
            }

            Assert.Fail($"{name} can't be reached");
        }
    }

    /// <summary>The default selection of a list looks for every marked row in the new rows, which would take minutes.</summary>
    [AvaloniaFact]
    public async Task Next_search_starts_at_once_with_everything_marked()
    {
        const int Count = 100_000;
        var tree = new FileTree(@"S:\");
        tree.AddChildren(FileTree.Root, Enumerable.Range(0, Count).Select(i => new NewEntry($"Sample {i:000000}.bin", i, i, 1, EntryFlags.None)).ToArray());
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        _shell.OpenSearch();
        var search = Assert.IsType<SearchPage>(_shell.Page);
        search.Text = "sample";
        await search.Loaded;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        screen.Window.GetVisualDescendants().OfType<ListBox>().Single().SelectAll();
        Assert.Equal((Count, $"Delete {Texts.Files(Count)}"), (search.Files.SelectedCount, search.Files.DeleteText));

        search.Text = "sample 0";
        // the rows change on this thread, right after the search itself
        var clock = Stopwatch.StartNew();
        await search.Loaded;
        screen.Settle();
        if (Environment.GetEnvironmentVariable("SUKOD_SHOTS") is { } shots)
            File.WriteAllText(Path.Combine(shots, "marked-search.txt"), $"next search {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"The next search took {clock.Elapsed}");
        Assert.Equal((Count, 0, "Delete"), (search.Files.Rows.Count, search.Files.SelectedCount, search.Files.DeleteText));
    }

    [AvaloniaFact]
    public async Task Shift_never_marks_from_a_row_of_the_search_before()
    {
        var search = await ScanAsync();
        search.Text = "part";
        await search.Loaded;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        foreach (var (change, byTouch) in new (Action, bool)[]
        {
            (() => search.Order = SearchPage.Orders[^1], false), (() => search.Text = "a", true), (() => search.Kind = SearchPage.Kinds[1], false),
        })
        {
            Click(2, RawInputModifiers.None);
            Click(4, RawInputModifiers.Shift);
            Assert.Equal([2, 3, 4], list.Selection.SelectedIndexes);
            change();
            await search.Loaded;
            screen.Settle();
            Assert.Empty(list.Selection.SelectedIndexes);

            // a finger that scrolls is no start either
            var from = screen.PointIn(list.ContainerFromIndex(3)!);
            var finger = screen.Window.TouchBegin(from);
            for (var step = 1; step <= 5; step++)
                screen.Window.TouchMove(finger, from + new Vector(0, step * 10));
            screen.Window.TouchEnd(finger, from + new Vector(0, 50));
            screen.Settle();
            Assert.Empty(list.Selection.SelectedIndexes);

            if (byTouch)
            {
                var at = screen.PointIn(list.ContainerFromIndex(5)!);
                screen.Window.TouchEnd(screen.Window.TouchBegin(at, RawInputModifiers.Shift), at, RawInputModifiers.Shift);
                screen.Settle();
            }
            else
            {
                Click(5, RawInputModifiers.Shift);
            }

            Assert.Equal([5], list.Selection.SelectedIndexes);
        }

        void Click(int row, RawInputModifiers keys)
        {
            var at = screen.PointIn(list.ContainerFromIndex(row)!, 0.4);
            screen.Window.MouseDown(at, MouseButton.Left, keys);
            screen.Window.MouseUp(at, MouseButton.Left, keys);
            screen.Settle();
        }
    }

    private async Task<SearchPage> ScanAsync()
    {
        _shell.OpenSearch();
        Assert.Same(_shell.Start, _shell.Page);
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        _shell.OpenSearch();
        return Assert.IsType<SearchPage>(_shell.Page);
    }
}
