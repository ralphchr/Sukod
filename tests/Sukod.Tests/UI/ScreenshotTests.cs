using Avalonia.Controls;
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
    [InlineData(360, false)]
    [InlineData(360, true)]
    [InlineData(720, true)]
    [InlineData(1280, true)]
    public async Task Nothing_in_the_header_is_cut_off(int width, bool cancel)
    {
        using var gate = new ManualResetEventSlim(!cancel);
        using var platform = new SamplePlatform
        {
            Files = new SampleDrive { Gate = gate },
            // the longest name there is, on Android
            Modes = [new(AccessMode.Standard, "All files access", AccessState.Granted, "Everything except the private folders of other apps.")],
        };
        var shell = new Shell(platform);
        using var screen = new Screen(new MainView(shell), width, 700);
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
        screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}");
        screen.CheckFits("bar", "actions");
        foreach (var tab in shell.Tabs.Skip(1).ToArray())
        {
            shell.Show(tab.Page);
            screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}-{tab.Name.ToLowerInvariant()}");
            screen.CheckFits("bar", "actions");
        }

        shell.OpenSearch();
        screen.Capture($"header-{width}{(cancel ? "-cancelled" : "")}-search");
        screen.CheckFits("bar", "filters");
    }
}
