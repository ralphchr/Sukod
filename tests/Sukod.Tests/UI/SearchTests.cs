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
        Assert.EndsWith("Files and folders with an unknown size are left out.", search.Note);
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

        void Capture(string name)
        {
            name = $"search-360-{name}{(dark ? "-dark" : "")}";
            screen.Capture(name);
            screen.CheckFits("bar", "filters");
            screen.CheckText(name);
            screen.CheckNames(name);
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
