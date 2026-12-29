using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

/// <summary>Draws every screen in light and dark, on a desktop and on a phone. Set SUKOD_SHOTS to a folder to keep the images.</summary>
public class ScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("desktop", 1280, 820, false)]
    [InlineData("desktop", 1280, 820, true)]
    [InlineData("phone", 412, 915, false)]
    [InlineData("phone", 412, 915, true)]
    [InlineData("sideways", 760, 360, false)]
    [InlineData("small-sideways", 640, 360, false)]
    public async Task All_screens_can_be_drawn(string device, int width, int height, bool dark)
    {
        var suffix = $"-{device}{(dark ? "-dark" : "")}";
        using var gate = new ManualResetEventSlim(true);
        using var platform = new SamplePlatform { Files = new SampleDrive { Gate = gate } };
        var shell = new Shell(platform);
        var view = new MainView(shell);
        using var screen = new Screen(view, width, height, dark);

        void Capture(string name)
        {
            // the test machine draws without a graphics card, where the app itself leaves blur out
            Glass.SetLevel(view, GlassLevel.Blur);
            screen.Capture(name + suffix);
            screen.CheckNames(name + suffix);
            screen.CheckText(name + suffix);
            Glass.SetLevel(view, GlassLevel.Translucent);
            screen.CheckText(name + suffix + ", no blur");
            screen.CheckRings(name + suffix);
        }

        await shell.Start.RefreshAsync();
        Capture("start");

        gate.Reset();
        var scan = shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var scanning = Assert.IsType<ScanningPage>(shell.Page);
        await Wait.UntilAsync(() => scanning.HasShare && scanning.Found > 0);
        Capture("scanning");
        gate.Set();
        await scan;
        var overview = Assert.IsType<OverviewPage>(shell.Page);
        await overview.Loaded;
        Capture("overview");
        var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.ScrollToEnd();
        Capture("overview-end");

        overview.ShowIssues();
        Capture("issues");
        Assert.IsType<IssuesPage>(shell.Page);
        Assert.Equal("Overview", shell.CurrentTab?.Name);

        var folders = Assert.IsType<FoldersPage>(shell.Tabs[2].Page);
        await folders.Loaded;
        shell.Show(folders);
        await folders.OpenAsync(folders.Rows.Single(row => row.Name == "Cloud files"));
        await folders.OpenAsync(folders.Rows[0]);
        folders.Close(folders.Rows[0]);
        await folders.OpenAsync(folders.Rows.Single(row => row.Name == "Games"));
        Capture("folders");
        var list = view.GetVisualDescendants().OfType<ListBox>().Single();
        list.Selection.SelectRange(folders.Rows.Count - 6, folders.Rows.Count - 4);
        list.ScrollIntoView(folders.Rows.Count - 1);
        Capture("folders-end");
        var deleting = folders.DeleteAsync(folders.Rows.Where(row => row.Name is "Cloud files" or "Windows" or ".cache" or "pagefile.sys").ToArray());
        await Wait.UntilAsync(() => shell.Dialog is not null);
        Capture("delete");
        shell.Back();
        await deleting;

        var breakdown = Assert.IsType<BreakdownPage>(shell.Tabs[3].Page);
        shell.Scan!.LookAt(FileTree.Root);
        shell.Show(breakdown);
        foreach (var part in breakdown.Views)
        {
            breakdown.View = part;
            await breakdown.Loaded;
            if (breakdown.ShowsFiles)
            {
                screen.Settle();
                view.GetVisualDescendants().OfType<ListBox>().Single(box => box.IsEffectivelyVisible).SelectedIndex = 1;
            }

            Capture("breakdown-" + part.Name.ToLowerInvariant());
        }

        breakdown.View = breakdown.Views[0];
        shell.Scan.LookAt(folders.Rows[0].Index);
        shell.Show(overview);
        shell.Show(breakdown);
        await breakdown.Loaded;
        Capture("breakdown-folder");

        shell.OpenSearch();
        var search = Assert.IsType<SearchPage>(shell.Page);
        screen.Settle();
        // the text cursor would count as a background
        screen.Window.FocusManager.Focus(null);
        Capture("search-empty");
        search.Text = "part";
        await search.Loaded;
        Capture("search");
        search.Kind = SearchPage.Kinds.Single(kind => kind.Name == "Pictures");
        search.Size = SearchPage.Sizes[3];
        await search.Loaded;
        Capture("search-filters");
        search.Text = "summer";
        await search.Loaded;
        Capture("search-nothing");
        var choices = view.GetVisualDescendants().OfType<ComboBox>().Single(box => search.Kind.Equals(box.SelectedItem));
        choices.IsDropDownOpen = true;
        screen.Capture("search-choices" + suffix);
        screen.CheckNames("search-choices" + suffix);
        choices.IsDropDownOpen = false;

        await overview.Save();
        shell.Show(shell.Start);
        await shell.Start.RefreshAsync();
        Capture("start-saved");

        // held in the middle, so the stop button can be seen
        gate.Reset();
        shell.Show(folders);
        deleting = folders.DeleteAsync([folders.Rows.Single(row => row.Name == "Music")]);
        await Wait.UntilAsync(() => shell.Dialog is { IsUnlocked: true });
        shell.Dialog!.Yes();
        await Wait.UntilAsync(() => shell.Work is { Text: "Deleting 1 item" });
        Capture("deleting");
        gate.Set();
        await deleting;
        shell.Show(shell.Start);

        var question = shell.Start.Saved[0].Remove();
        Capture("question");
        shell.Back();
        await question;

        shell.OpenSettings();
        Capture("settings");
    }

    [AvaloniaTheory]
    [InlineData(320)]
    [InlineData(360)]
    public async Task Largest_numbers_are_not_cut_off_on_a_small_phone(int width)
    {
        const long TB = 1L << 40;
        const long Most = 1000L << 30;
        using var gate = new ManualResetEventSlim();
        using var platform = new SamplePlatform
        {
            Files = new SampleDrive { Gate = gate },
            Locations = [new(SamplePlatform.Drive, "System drive", LocationKind.Drive, new DriveUsage(TB, TB - Most))],
        };
        var shell = new Shell(platform);
        using var screen = new Screen(new MainView(shell), width, 2400);
        await shell.Start.RefreshAsync();
        Check("start");

        var tree = new FileTree(@"S:\");
        // hidden, so that both large numbers are at their longest
        tree.AddChildren(FileTree.Root, [new("Closed", 0, 0, 0, EntryFlags.Folder | EntryFlags.Unreadable),
            .. Enumerable.Range(0, 123_456).Select(i => new NewEntry($"{i}", i == 0 ? Most : 0, i == 0 ? Most : 0, 1, EntryFlags.Hidden))]);
        tree.Complete();
        shell.Use(SamplePlatform.Scan(tree, usage: new DriveUsage(TB, TB - Most)));
        var overview = (OverviewPage)shell.Tabs[1].Page;
        await overview.Loaded;
        shell.Show(overview);
        Assert.StartsWith("123,456 files", overview.CountText);
        Check("overview");

        var scan = shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        await Wait.UntilAsync(() => shell.Page is ScanningPage { Found: > 0 });
        Check("scanning");
        gate.Set();
        await scan;

        void Check(string place)
        {
            screen.Capture($"numbers-{place}-{width}");
            var fields = screen.Window.GetVisualDescendants().OfType<ColourField>().Where(field => field.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(fields);
            foreach (var field in fields)
            {
                foreach (var text in field.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !text.Classes.Contains("cut")))
                {
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"{place}: \"{text.Text ?? text.Inlines?.Text}\" is cut off");
                    var end = text.TranslatePoint(new Point(text.Bounds.Width, 0), field)!.Value.X;
                    Assert.True(end <= field.Bounds.Width - field.Padding.Right + 0.5, $"{place}: \"{text.Text ?? text.Inlines?.Text}\" ends at {end} of {field.Bounds.Width}");
                }
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(320, 640, false)]
    [InlineData(320, 640, true)]
    [InlineData(360, 700, false)]
    [InlineData(360, 700, true)]
    [InlineData(640, 360, false)]
    [InlineData(640, 360, true)]
    [InlineData(720, 700, true)]
    [InlineData(1280, 700, true)]
    public async Task Nothing_in_the_header_is_cut_off(int width, int height, bool cancel)
    {
        using var gate = new ManualResetEventSlim(!cancel);
        using var platform = new SamplePlatform
        {
            Files = new SampleDrive { Gate = gate },
            // as on Android
            Modes =
            [
                new(AccessMode.Standard, "All files access", AccessState.Granted, "Everything except the private folders of other apps."),
                new(AccessMode.Shizuku, "Shizuku", AccessState.Unavailable, ""),
            ],
        };
        var shell = new Shell(platform);
        using var screen = new Screen(new MainView(shell), width, height);
        await shell.Start.RefreshAsync();
        screen.Capture();
        screen.CheckFits("bar", "actions");

        var scan = shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        if (cancel)
        {
            await Task.Delay(100);
            shell.Back();
        }

        await scan;
        Assert.Equal((cancel, true), (shell.IsCancelled, shell.IsLimited));
        // room for one more page with a long name
        if (shell.Tabs.Count == 4)
            shell.Tabs.Add(new Tab("Duplicates", "IconFolders", new FoldersPage(shell, shell.Scan!)));
        screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}");
        screen.CheckFits("bar", "actions");
        foreach (var tab in shell.Tabs.Skip(1).ToArray())
        {
            shell.Show(tab.Page);
            screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}-{tab.Name.ToLowerInvariant()}");
            screen.CheckFits("bar", "actions");
            var tabs = screen.Window.GetVisualDescendants().OfType<FloatingBar>().Single().GetVisualDescendants().OfType<TabStripItem>().ToList();
            Assert.Equal(5, tabs.Count);
            Assert.All(tabs, item => Assert.True(item.Bounds is { Width: >= 44, Height: >= 44 }, $"{item.Bounds}"));
            var middle = tabs[0].TranslatePoint(default, screen.Window)!.Value.Y;
            if (width < MainView.Narrow)
                Assert.True(height == 360 ? middle < 44 : middle > height - 88, $"The tabs are at {middle}.");
        }

        shell.OpenSearch();
        screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}-search");
        screen.CheckFits("bar");
        // they scroll where there is no room for all of them
        if (height > 360 && width >= MainView.Narrow)
            screen.CheckFits("filters");
    }
}
