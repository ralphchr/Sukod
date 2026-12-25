using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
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

        Assert.StartsWith("At least ", page.Summary);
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

        var video = page.Files.Rows.First(row => row.Name.StartsWith("Videos"));
        page.Files.SelectedCount = 1;
        var deleting = page.Files.DeleteAsync([video]);
        while (_shell.Dialog is null)
            await Task.Delay(10);
        _shell.Dialog.Yes();
        await deleting;
        await page.Loaded;

        Assert.DoesNotContain(page.Files.Rows, row => row.Index == video.Index);
        Assert.Equal((1000, 0), (page.Files.Rows.Count, page.Files.SelectedCount));
    }

    [AvaloniaFact]
    public async Task Page_follows_the_folder_and_the_last_choice_wins()
    {
        var page = await ScanAsync();
        var videos = Tree.Children(FileTree.Root).First;
        while (Tree.Name(videos) != "Videos")
            videos++;

        _shell.Show(_shell.Tabs[1].Page);
        _shell.Scan!.LookAt(videos);
        _shell.Show(page);
        await page.Loaded;
        Assert.Equal(("Videos", @"S:\Videos", true), (page.Title, page.Path, page.IsInsideFolder));
        Assert.Equal("Videos", Assert.Single(page.Rows).Name);

        // both loads run at once, and the slower first one must not replace the second
        page.View = page.Views[1];
        var first = page.Loaded;
        page.ShowEverything();
        await Task.WhenAll(first, page.Loaded);
        Assert.False(page.IsInsideFolder);
        Assert.Equal(Tree.Size(FileTree.Root), page.Rows.Sum(row => row.Size));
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
        Assert.Equal((true, "Delete 1 item"), (page.Files.HasOneSelected, page.Files.DeleteText));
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
