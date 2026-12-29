using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

/// <summary>
/// Makes the same set of pictures of every page and question, from invented files only. Set SUKOD_SHOTS to a folder and run
/// this class. README and store pictures come from here.
/// </summary>
public sealed class SamplePicturesTests : IDisposable
{
    private const long GB = SampleDisk.GB;

    /// <summary>These are also made with twice the pixels, for the README.</summary>
    private static readonly string[] _forReadme =
        ["overview-wide", "folders-marked-wide", "map-wide-dark", "duplicates-marked-wide", "overview-phone", "map-phone-dark"];

    private readonly SamplePlatform _sample = new();
    private SampleDisk _disk = null!;

    public void Dispose() => _sample.Dispose();

    [AvaloniaTheory]
    [InlineData("wide", 1280, 800, false, false)]
    [InlineData("wide", 1280, 800, true, false)]
    [InlineData("wide", 1280, 800, false, true)]
    [InlineData("small", 900, 600, false, false)]
    [InlineData("small", 900, 600, true, false)]
    [InlineData("phone", 412, 915, false, false)]
    [InlineData("phone", 412, 915, true, false)]
    [InlineData("phone", 412, 915, true, true)]
    [InlineData("phone360", 360, 740, false, false)]
    [InlineData("phone360", 360, 740, true, false)]
    public async Task Every_page_and_question(string device, int width, int height, bool dark, bool reduced)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUKOD_SHOTS")), "Set SUKOD_SHOTS to a folder for the pictures.");
        var isPhone = device.StartsWith("phone");
        var (root, name) = isPhone ? ("/storage/emulated/0", "Internal storage") : (@"D:\", "Games and media (D:)");
        var usage = isPhone ? new DriveUsage(119 * GB, 27 * GB) : new DriveUsage(931 * GB, 182 * GB);
        if (isPhone)
            UsePhone(usage);
        else
            UseComputer(usage);
        _disk = isPhone ? SampleDisk.Phone() : SampleDisk.Computer();
        var shell = new Shell(Fake.Of<IPlatform>((member, arguments) => member switch
        {
            "CreateLister" or "get_Remover" => _disk,
            "get_ProtectedPaths" => new ProtectedPaths([@"D:\Windows.old", "/storage/emulated/0/Android"], [@"D:\pagefile.sys"]),
            _ => typeof(IPlatform).GetMethod(member)!.Invoke(_sample, arguments),
        }));
        shell.Settings.ReduceEffects = reduced;
        var view = new MainView(shell);
        using var screen = new Screen(view, width, height, dark);

        await shell.Start.RefreshAsync();
        Capture("start");

        // the scanner only takes full paths of this system, and on Windows a single slash is none
        var (scanned, slow) = isPhone ? (SampleDisk.Phone("//storage/emulated/0"), "Pictures") : (_disk, "Projects");
        (var results, _disk) = (_disk, scanned);
        _disk.Slow = slow;
        _disk.Gate.Reset();
        var running = shell.ScanAsync(isPhone ? "/" + root : root, name, AccessMode.Standard);
        var scanning = Assert.IsType<ScanningPage>(shell.Page);
        await Wait.UntilAsync(() => scanning.Found > (isPhone ? 60 : 600) * GB);
        Capture("scanning");
        scanning.Cancel();
        _disk.Gate.Set();
        await running;

        (_disk, var gate) = (results, results.Gate);
        Use(stoppedAt: slow);
        await OverviewAsync("overview-stopped");
        Use();
        var overview = await OverviewAsync("overview");
        view.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
        Capture("overview-end");
        overview.ShowIssues();
        Capture("issues");

        var folders = (FoldersPage)shell.Tabs[2].Page;
        shell.Show(folders);
        await folders.Loaded;
        Capture("folders");
        await folders.OpenAsync(folders.Rows[0]);
        await folders.OpenAsync(folders.Rows[1]);
        List().SelectedIndex = 3;
        Capture("folders-marked");
        List().Selection.SelectRange(3, 5);
        Capture("folders-several");
        List().Selection.Clear();
        folders.LookAt(FileTree.Root);
        foreach (var picture in new[] { FolderView.Map, FolderView.Ring })
        {
            folders.View = picture;
            await PictureAsync(picture.ToString().ToLowerInvariant());
            folders.LookAt(folders.Rows[0].Index);
            await PictureAsync(picture.ToString().ToLowerInvariant() + "-inside");
            shell.Back();
            await PictureAsync(picture.ToString().ToLowerInvariant() + "-back");
            folders.LookAt(FileTree.Root);
        }

        folders.View = FolderView.List;
        await QuestionsAsync();

        var breakdown = (BreakdownPage)shell.Tabs[3].Page;
        shell.Show(breakdown);
        foreach (var part in breakdown.Views)
        {
            breakdown.View = part;
            await breakdown.Loaded;
            Capture("breakdown-" + part.Name.ToLowerInvariant());
        }

        await DuplicatesAsync();
        await SearchAsync();

        await overview.Save();
        Capture("saved");
        shell.DismissNotice();
        shell.Show(shell.Start);
        await shell.Start.RefreshAsync();
        Capture("start-saved");
        var removing = shell.Start.Saved[0].Remove();
        Capture("question-saved");
        shell.Back();
        await removing;

        if (!isPhone)
        {
            _disk = SampleDisk.ComputerBefore();
            Use(daysAgo: 23);
            await shell.Start.RefreshAsync();
            await shell.Start.Saved[0].Compare();
            Capture("compare");
            view.GetVisualDescendants().OfType<CompareView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
            Capture("compare-end");
        }
        else
        {
            foreach (var state in new[] { AccessState.NeedsApproval, AccessState.Granted })
            {
                _sample.AppUsageState = state;
                shell.Show(overview);
                overview.ShowApps();
                await ((AppsPage)shell.Page).Loaded;
                Capture(state == AccessState.Granted ? "apps" : "apps-access");
            }
        }

        shell.OpenSettings();
        Capture("settings");
        ((SettingsPage)shell.Page).ShowLicences();
        Capture("licences");

        await ExtremeAsync();
        if (isPhone)
        {
            (_disk, name, usage) = (SampleDisk.Device(), "Whole device", new DriveUsage(119 * GB, 27 * GB));
            Use(mode: AccessMode.Root);
            (await OverviewAsync("root-overview")).ShowIssues();
            Capture("root-issues");
        }

        RowList List() => view.GetVisualDescendants().OfType<RowList>().Single(list => list.IsEffectivelyVisible);

        void Capture(string shot)
        {
            Glass.SetLevel(view, reduced ? GlassLevel.Solid : GlassLevel.Blur);
            var picture = $"{shot}-{device}{(dark ? "-dark" : "")}{(reduced ? "-reduced" : "")}";
            screen.Capture("sample-" + picture);
            if (!_forReadme.Contains(picture))
                return;
            screen.Window.SetRenderScaling(2);
            screen.Capture("readme-" + picture);
            screen.Window.SetRenderScaling(1);
        }

        void Use(int daysAgo = 0, string? stoppedAt = null, AccessMode mode = AccessMode.Standard)
        {
            var scan = new OpenScan(_disk.Scan(usage, daysAgo, stoppedAt, mode), name);
            IsFromThisSystem(scan) = true;
            shell.Use(scan);
        }

        async Task<OverviewPage> OverviewAsync(string shot)
        {
            var page = (OverviewPage)shell.Tabs[1].Page;
            shell.Show(page);
            await page.Loaded;
            Capture(shot);
            return page;
        }

        async Task PictureAsync(string shot)
        {
            // the first round only finds out how much room there is
            for (var round = 0; round < 3; round++)
            {
                screen.Settle();
                await view.GetVisualDescendants().OfType<EntryChart>().Single().Ready;
            }

            Capture(shot);
        }

        async Task QuestionsAsync()
        {
            var files = folders.Rows.Where(row => row.Depth == 2).Take(3).ToArray();
            _disk.InUse = files[1].Name;
            gate.Reset();
            var deleting = folders.DeleteAsync(files);
            await Wait.UntilAsync(() => shell.Dialog is { IsUnlocked: true });
            Capture("question");
            shell.Dialog!.Yes();
            if (isPhone)
            {
                await Wait.UntilAsync(() => shell.Dialog is { IsDangerous: true, IsUnlocked: true });
                Capture("question-for-good");
                // Windows has no such paths, so here everything fails at once
                shell.Dialog!.Yes();
            }
            else
            {
                await Wait.UntilAsync(() => shell.Work is { Text: "Deleting 3 files" });
                Capture("deleting");
            }

            gate.Set();
            await deleting;
            Capture("deleting-failed");
            shell.DismissNotice();
            folders.LookAt(FileTree.Root);
        }

        async Task DuplicatesAsync()
        {
            var page = (DuplicatesPage)shell.Tabs[4].Page;
            shell.Show(page);
            Capture("duplicates-start");
            _disk.Slow = isPhone ? "Lake" : "forest";
            gate.Reset();
            var searching = page.SearchAsync();
            await Wait.UntilAsync(() => page.BytesRead > 0 || page.ProgressText.Length > 0);
            Capture("duplicates-searching");
            gate.Set();
            await searching;
            Capture("duplicates");
            page.KeepNewest();
            Capture("duplicates-marked");
        }

        async Task SearchAsync()
        {
            shell.OpenSearch();
            var page = (SearchPage)shell.Page;
            screen.Settle();
            screen.Window.FocusManager.Focus(null);
            Capture("search-empty");
            page.Text = "road";
            await page.Loaded;
            Capture("search");
            page.Text = "";
            page.Kind = SearchPage.Kinds.Single(kind => kind.Name == "Videos");
            page.Size = SearchPage.Sizes[1];
            await page.Loaded;
            screen.Settle();
            List().SelectedIndex = 1;
            Capture("search-marked");
            page.Text = "nothing like this";
            await page.Loaded;
            Capture("search-nothing");
        }

        async Task ExtremeAsync()
        {
            _disk = SampleDisk.Extreme(root);
            usage = new DriveUsage(4096 * GB, 1096 * GB);
            Use();
            await OverviewAsync("extreme-overview");
            folders = (FoldersPage)shell.Tabs[2].Page;
            shell.Show(folders);
            await folders.Loaded;
            await folders.OpenAsync(folders.Rows[2]);
            List().SelectedIndex = 0;
            Capture("extreme-folders");
            folders.View = FolderView.Map;
            await PictureAsync("extreme-map");
            folders.View = FolderView.Ring;
            await PictureAsync("extreme-ring");
            folders.LookAt(folders.Rows.Single(row => row.Name == "Empty folder").Index);
            await PictureAsync("empty-folder");
            folders.View = FolderView.List;
            var deleting = folders.DeleteAsync([folders.Rows[0], folders.Rows[1]]);
            await Wait.UntilAsync(() => shell.Dialog is not null);
            Capture("extreme-question");
            shell.Back();
            await deleting;

            _disk = new SampleDisk(root);
            Use();
            await OverviewAsync("empty-overview");
            shell.Show(shell.Tabs[2].Page);
            Capture("empty-folders");
            shell.Show(shell.Tabs[3].Page);
            await ((BreakdownPage)shell.Page).Loaded;
            Capture("empty-breakdown");
        }
    }

    // it decides whether Delete is offered, so only the pictures of a phone can turn it on, and the app has no way to
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<IsFromThisSystem>k__BackingField")]
    private static extern ref bool IsFromThisSystem(OpenScan scan);

    private void UseComputer(DriveUsage usage)
    {
        _sample.Modes =
        [
            new(AccessMode.Standard, "Limited", AccessState.Granted, "Finds everything your Windows account can read. Some system folders stay closed."),
            new(AccessMode.Full, "Full access", AccessState.NeedsApproval, "Also reads protected system folders. Windows asks for permission first."),
        ];
        _sample.Locations =
        [
            new(@"C:\", "Windows (C:)", LocationKind.Drive, new DriveUsage(476 * GB, 88 * GB)),
            new(@"D:\", "Games and media (D:)", LocationKind.Drive, usage),
            new(@"E:\", "Backup stick (E:)", LocationKind.RemovableDrive, new DriveUsage(115 * GB, 6 * GB)),
        ];
    }

    private void UsePhone(DriveUsage usage)
    {
        _sample.Modes =
        [
            new(AccessMode.Standard, "All files access", AccessState.Granted, "Finds everything in shared storage and on SD cards. Android keeps the private files of other apps closed."),
            new(AccessMode.Shizuku, "Shizuku", AccessState.Unavailable, "Shizuku is not installed. With it, Sukod can also list the files of other apps.", Experimental: true),
            new(AccessMode.Root, "Root", AccessState.Unavailable, "This phone is not rooted.", Experimental: true),
        ];
        _sample.Locations =
        [
            new("/storage/emulated/0", "Internal storage", LocationKind.InternalStorage, usage),
            new("/storage/1A2B-3C4D", "SD card", LocationKind.SdCard, new DriveUsage(59 * GB, 21 * GB)),
        ];
        _sample.AppUsageState = AccessState.NeedsApproval;
        _sample.Apps = () => new(
        [
            new("Sky Racer Mobile", "org.sample.racer", 2_140L << 20, 860L << 20, 212L << 20),
            new("Messages", "org.sample.messages", 184L << 20, 1_920L << 20, 640L << 20),
            new("Offline maps", "org.sample.maps", 96L << 20, 1_480L << 20, 44L << 20),
            new("Podcast player", "org.sample.podcasts", 61L << 20, 720L << 20, 310L << 20),
            new("Camera", "org.sample.camera", 240L << 20, 12L << 20, 88L << 20),
            new("Weather station", "org.sample.weather", 48L << 20, 21L << 20, 9L << 20),
        ], []);
    }
}
