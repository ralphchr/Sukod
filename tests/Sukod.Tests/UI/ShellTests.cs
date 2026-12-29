using System.Reflection;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class ShellTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public ShellTests() => _shell = new Shell(_platform);

    private StartPage Start => _shell.Start;

    public void Dispose() => _platform.Dispose();

    /// <summary>A button bound to an overloaded method runs the one with a parameter, even a private one, and passes null.</summary>
    [Fact]
    public void No_button_is_bound_to_a_method_with_a_parameter()
    {
        const string end = "!CommandExecuteTrampoline";
        var methods = typeof(Shell).Assembly.GetType("CompiledAvaloniaXaml.XamlIlTrampolines", throwOnError: true)!
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Select(method => method.Name).Where(name => name.EndsWith(end)).ToArray();
        Assert.NotEmpty(methods);
        Assert.All(methods, name => Assert.EndsWith("_0" + end, name));
    }

    [AvaloniaFact]
    public async Task Declined_full_access_still_scans_and_is_labelled_limited()
    {
        await Start.RefreshAsync();
        Assert.Equal(AccessMode.Full, Start.Mode);

        await Start.Locations[0].Scan();

        Assert.Equal([AccessMode.Full], _platform.Requests);
        Assert.IsType<OverviewPage>(_shell.Page);
        Assert.Equal(AccessMode.Standard, _shell.Scan!.Result.Mode);
        Assert.True(_shell.IsLimited);
        Assert.Equal("Limited", _shell.AccessText);
    }

    [AvaloniaTheory]
    [InlineData(AccessMode.Full, "Limited", "Full access")]
    [InlineData(AccessMode.Shizuku, "Standard", "Shizuku")]
    [InlineData(AccessMode.Root, "Standard", "Root")]
    public async Task Header_names_the_access_that_is_on_and_not_the_chosen_one(AccessMode chosen, string before, string after)
    {
        if (chosen != AccessMode.Full)
            _platform.Modes = [new(AccessMode.Standard, "All files access", AccessState.Granted, ""),
                new(AccessMode.Shizuku, "Shizuku", AccessState.NeedsApproval, ""), new(AccessMode.Root, "Root", AccessState.NeedsApproval, "")];
        await Start.RefreshAsync();
        Start.Choose(Start.Modes.Single(item => item.Info.Mode == chosen));
        Assert.Equal((before, chosen), (_shell.AccessText, Start.Mode));

        // it is declined
        await Start.Locations[0].Scan();
        Assert.Equal([chosen], _platform.Requests);
        _shell.Show(Start);
        await Start.RefreshAsync();
        Assert.Equal((before, chosen), (_shell.AccessText, Start.Mode));

        _platform.Modes = [.. _platform.Modes.Select(info => info with { State = AccessState.Granted })];
        await Start.RefreshAsync();
        Assert.Equal((after, chosen), (_shell.AccessText, Start.Mode));
    }

    [AvaloniaFact]
    public async Task Choosing_standard_access_asks_for_nothing()
    {
        await Start.RefreshAsync();
        Start.Modes[0].IsSelected = true;
        Assert.Equal("Limited", _shell.AccessText);
        Assert.False(Start.Modes[1].IsSelected);
        await Start.RefreshAsync();

        await Start.Locations[0].Scan();

        Assert.Empty(_platform.Requests);
        Assert.Equal(AccessMode.Standard, _shell.Scan!.Result.Mode);
    }

    [AvaloniaFact]
    public async Task Nothing_can_be_scanned_until_file_access_is_allowed()
    {
        _platform.Modes = [new(AccessMode.Standard, "All files access", AccessState.NeedsApproval, "")];
        _platform.Answer = AccessRequestResult.SettingsOpened;
        await Start.RefreshAsync();
        Assert.False(Start.Locations[0].CanScan);
        Assert.Equal("No file access", _shell.AccessText);

        await Start.Locations[0].Scan();
        Assert.Empty(_platform.Requests);
        Assert.Same(Start, _shell.Page);

        await Start.Allow();
        Assert.Equal([AccessMode.Standard], _platform.Requests);
        Assert.NotNull(Start.Missing);

        _platform.Modes = [new(AccessMode.Standard, "All files access", AccessState.Granted, "")];
        await Start.ResumedAsync();
        Assert.Null(Start.Missing);
        await Start.Locations[0].Scan();
        Assert.NotNull(_shell.Scan);
    }

    [AvaloniaFact]
    public async Task Header_of_a_phone_has_a_short_name_that_opens_its_explanation()
    {
        _platform.Modes =
        [
            new(AccessMode.Standard, "All files access", AccessState.Granted, "Finds everything in shared storage."),
            new(AccessMode.Shizuku, "Shizuku", AccessState.Granted, "Also lists the files of other apps.", Experimental: true),
        ];
        using var screen = new Screen(new MainView(_shell), 360, 740);
        await Start.RefreshAsync();
        Start.Choose(Start.Modes[1]);
        Assert.Equal(("Shizuku", "Shizuku access", "Also lists the files of other apps."), (_shell.AccessText, _shell.AccessLabel, _shell.AccessExplanation));

        await _shell.ScanAsync(SamplePlatform.Drive, "Internal storage", AccessMode.Standard);
        Assert.Equal(("Standard", "Standard access, limited", true), (_shell.AccessText, _shell.AccessLabel, _shell.IsIncomplete));
        screen.Capture();
        var chip = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Explain");
        Assert.True(chip.Bounds is { Width: >= 44, Height: >= 44 });
        Assert.Equal("Standard access, limited", ControlAutomationPeer.CreatePeerForElement(chip).GetName());
        var place = screen.PointIn(chip);
        screen.Window.TouchEnd(screen.Window.TouchBegin(place), place);
        screen.Capture("header-explained-360");
        Assert.Equal(_shell.AccessHint, Assert.IsType<TextBlock>(Assert.IsType<Flyout>(chip.Flyout).Content).Text);
        Assert.True(chip.Flyout!.IsOpen);
    }

    [AvaloniaFact]
    public async Task Scan_waits_for_the_system_settings_and_then_starts_by_itself()
    {
        _platform.Answer = AccessRequestResult.SettingsOpened;
        await Start.RefreshAsync();
        await Start.Locations[0].Scan();
        Assert.Null(_shell.Scan);
        Assert.StartsWith("Turn on access", _shell.Notice!.Text);
        var during = new List<Notice?>();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Shell.Page) && _shell.Page is ScanningPage)
                during.Add(_shell.Notice);
        };

        _platform.Modes = [_platform.Modes[0], _platform.Modes[1] with { State = AccessState.Granted }];
        await Start.ResumedAsync();

        Assert.Equal(AccessMode.Full, _shell.Scan!.Result.Mode);
        // it was about the scan that has started
        Assert.Null(Assert.Single(during));
        Assert.Null(_shell.Notice);
    }

    [AvaloniaFact]
    public async Task Window_closes_when_a_copy_with_more_access_starts()
    {
        _platform.Answer = AccessRequestResult.Restarting;
        var closed = false;
        _shell.CloseRequested += () => closed = true;
        await Start.RefreshAsync();

        await Start.Locations[0].Scan();

        Assert.True(closed);
        Assert.Null(_shell.Scan);
    }

    [AvaloniaFact]
    public async Task Restarted_app_continues_with_its_scan()
    {
        _platform.StartupScanPath = SamplePlatform.Drive;
        _platform.Modes = [_platform.Modes[0], _platform.Modes[1] with { State = AccessState.Granted }];

        await Start.ContinueAsync();

        Assert.Equal(AccessMode.Full, _shell.Scan!.Result.Mode);
        Assert.Equal("System drive", _shell.Scan.Name);
        Assert.False(_shell.IsLimited);
    }

    [AvaloniaFact]
    public async Task Restarted_scan_of_a_folder_is_called_by_its_name()
    {
        _platform.StartupScanPath = @"S:\Photos";
        await Start.ContinueAsync();
        var overview = Assert.IsType<OverviewPage>(_shell.Page);
        Assert.Equal(("Photos", @"S:\Photos"), (overview.Title, overview.Path));
    }

    [AvaloniaFact]
    public async Task Unreadable_place_returns_to_the_start_with_the_reason()
    {
        await _shell.ScanAsync(@"X:\", "Missing", AccessMode.Standard);

        Assert.Same(Start, _shell.Page);
        Assert.Contains("Missing couldn't be scanned", _shell.Notice!.Text);
    }

    [AvaloniaFact]
    public async Task Access_that_cannot_be_read_is_told_and_a_promised_scan_starts_after_the_next_try()
    {
        _platform.Answer = AccessRequestResult.SettingsOpened;
        await Start.RefreshAsync();
        await Start.Locations[0].Scan();
        _platform.AccessFailure = new InvalidOperationException("binder");

        await Start.ResumedAsync();
        Assert.Equal(("The access and the places to scan couldn't be read.", "Try again"), (_shell.Notice!.Text, _shell.Notice.ActionText));
        // what it knew before is still there
        Assert.True(Start.CanScan);
        Assert.NotEmpty(Start.Locations);
        Assert.Null(_shell.Scan);
        // a new window reads the access twice when the app comes back
        await Start.ResumedAsync();

        _platform.AccessFailure = null;
        _platform.Modes = [_platform.Modes[0], _platform.Modes[1] with { State = AccessState.Granted }];
        _shell.Notice.Act();
        await Wait.UntilAsync(() => _shell.Scan is not null);
        Assert.Equal(AccessMode.Full, _shell.Scan!.Result.Mode);
        Assert.Null(_shell.Notice);
    }

    [AvaloniaFact]
    public async Task Promised_scan_does_not_start_later_when_the_failure_was_closed()
    {
        _platform.Answer = AccessRequestResult.SettingsOpened;
        await Start.RefreshAsync();
        await Start.Locations[0].Scan();
        _platform.AccessFailure = new InvalidOperationException("binder");
        await Start.ResumedAsync();
        _shell.DismissNotice();

        _platform.AccessFailure = null;
        _platform.Modes = [_platform.Modes[0], _platform.Modes[1] with { State = AccessState.Granted }];
        await Start.ResumedAsync();
        Assert.Same(Start, _shell.Page);
        Assert.Null(_shell.Scan);
        Assert.Null(_shell.Notice);
    }

    [AvaloniaFact]
    public async Task Promised_scan_is_forgotten_when_another_one_is_started()
    {
        _platform.Answer = AccessRequestResult.SettingsOpened;
        await Start.RefreshAsync();
        await Start.Locations[0].Scan();

        Start.Choose(Start.Modes[0]);
        await Start.Locations[0].Scan();
        var scan = _shell.Scan;
        Assert.NotNull(scan);
        Assert.Null(_shell.Notice);
        await Start.ResumedAsync();
        Assert.Same(scan, _shell.Scan);
    }

    [AvaloniaFact]
    public async Task Access_that_cannot_be_read_at_the_start_is_told_until_it_works()
    {
        _platform.AccessFailure = new InvalidOperationException("binder");
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        await Wait.UntilAsync(() => _shell.Notice is not null);
        Assert.False(Start.CanScan);

        _platform.AccessFailure = null;
        _shell.Show(Start);
        await Wait.UntilAsync(() => Start.CanScan && Start.Locations.Count > 0);
        Assert.Null(_shell.Notice);
    }

    [AvaloniaFact]
    public async Task Failure_without_a_list_goes_when_something_new_starts()
    {
        await _shell.ScanAsync(@"X:\", "Missing", AccessMode.Standard);
        Assert.NotNull(_shell.Notice);
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        Assert.Null(_shell.Notice);

        await _shell.RunAsync(new Work("Searching"), () => throw new IOException("Out of memory."), "The search didn't work.");
        Assert.NotNull(_shell.Notice);
        await _shell.RunAsync(new Work("Searching"), () => Task.CompletedTask, "The search didn't work.");
        Assert.Null(_shell.Notice);
    }

    [AvaloniaFact]
    public async Task Place_without_a_known_size_says_so()
    {
        _platform.Locations = [new("N:\\", "Network drive", LocationKind.Drive, null), new("M:\\", "Media", LocationKind.Drive, new DriveUsage(100, 25))];
        await Start.RefreshAsync();

        Assert.Equal(["Size unknown", "25 B free, 75% full"], Start.Locations.Select(place => place.Details));
    }

    [AvaloniaFact]
    public async Task Any_error_ends_the_scan_page_and_the_next_scan_works()
    {
        foreach (var error in new Exception[] { new InvalidOperationException("No access."), new OutOfMemoryException("Memory is full.") })
        {
            _platform.Failure = error;
            await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);

            Assert.Same(Start, _shell.Page);
            Assert.Equal($"System drive couldn't be scanned. {error.Message}", _shell.Notice!.Text);
            Assert.False(_shell.Back());
        }

        _platform.Failure = null;
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        Assert.IsType<OverviewPage>(_shell.Page);
    }

    [AvaloniaFact]
    public async Task Clicking_scan_twice_asks_once_and_scans_once()
    {
        var answer = new TaskCompletionSource<AccessRequestResult>();
        _platform.Ask = () => answer.Task;
        await Start.RefreshAsync();

        var first = Start.Locations[0].Scan();
        await Start.Locations[1].Scan();
        answer.SetResult(AccessRequestResult.Declined);
        await first;

        Assert.Single(_platform.Requests);
        Assert.Equal(1, _platform.Scans);
        Assert.Equal("System drive", _shell.Scan!.Name);
    }

    [AvaloniaFact]
    public async Task Scanning_again_during_a_scan_shows_the_running_one()
    {
        using var gate = new ManualResetEventSlim();
        using var platform = new SamplePlatform { Files = new SampleDrive { Gate = gate } };
        var shell = new Shell(platform);
        await shell.Start.RefreshAsync();
        gate.Set();
        await shell.Start.Locations[0].Scan();
        var overview = Assert.IsType<OverviewPage>(shell.Page);

        gate.Reset();
        var scan = overview.ScanAgain();
        var running = Assert.IsType<ScanningPage>(shell.Page);
        shell.Show(overview);
        await overview.ScanAgain();
        Assert.Same(running, shell.Page);
        shell.Show(overview);
        await shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        Assert.Same(running, shell.Page);

        Assert.True(shell.Back());
        await scan;
        Assert.Equal(2, platform.Scans);
        Assert.Equal(2, platform.Requests.Count);
        Assert.True(shell.IsCancelled);
    }

    [AvaloniaFact]
    public async Task Failed_access_request_gives_a_message_and_can_be_tried_again()
    {
        _platform.Ask = () => throw new InvalidOperationException("The prompt is missing.");
        await Start.RefreshAsync();
        await Start.Locations[0].Scan();
        Assert.Equal("Sukod couldn't ask for access. The prompt is missing.", _shell.Notice!.Text);
        Assert.Same(Start, _shell.Page);

        _shell.Notice = null;
        _platform.Modes = [new(AccessMode.Standard, "All files access", AccessState.NeedsApproval, "")];
        await Start.RefreshAsync();
        await Start.Allow();
        Assert.NotNull(_shell.Notice);

        _platform.Ask = null;
        await Start.Allow();
        Assert.Equal("Access is still off. Sukod can't scan without it.", _shell.Notice!.Text);
        Assert.Equal(3, _platform.Requests.Count);
    }

    [AvaloniaFact]
    public async Task Cancelled_scan_shows_what_was_found_and_says_so()
    {
        using var gate = new ManualResetEventSlim();
        using var platform = new SamplePlatform { Files = new SampleDrive { Gate = gate } };
        var shell = new Shell(platform);
        await shell.Start.RefreshAsync();

        // a folder, so there is no drive usage to compare with
        var scan = shell.ScanAsync(@"S:\Photos", "Photos", AccessMode.Standard);
        var scanning = Assert.IsType<ScanningPage>(shell.Page);
        shell.OpenSettings();
        Assert.True(shell.Back());
        Assert.Same(scanning, shell.Page);
        await Task.Delay(100);
        Assert.True(shell.Back());
        await scan;

        Assert.True(shell.IsCancelled);
        Assert.Equal("Limited, cancelled", shell.AccessText);
        var overview = Assert.IsType<OverviewPage>(shell.Page);
        Assert.False(overview.HasUsage);
        Assert.False(overview.HasIssues);
        Assert.Contains("cancelled", overview.IssueText);
        Assert.False(overview.KnowsUnaccounted);
        Assert.Contains("cancelled", overview.UnaccountedText);
    }

    [AvaloniaTheory]
    [InlineData(0, 0, "Everything in this folder was read.", null)]
    [InlineData(0, 2, "Everything was read. 2 items left out on purpose.", "2 items left out on purpose")]
    [InlineData(1, 2, "1 item couldn't be read, 2 items left out on purpose", "1 item couldn't be read, 2 items left out on purpose")]
    [InlineData(1, 0, "1 item couldn't be read", "1 item couldn't be read")]
    public void Places_left_out_on_purpose_are_listed_but_never_missing(int unread, int leftOut, string text, string? title)
    {
        var tree = new FileTree("/");
        tree.AddChildren(FileTree.Root, [new("a", 5, 5, 1, EntryFlags.None)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree, mode: AccessMode.Root, issues:
        [
            .. Enumerable.Repeat(new ScanIssue("/proc", IssueReason.LeftOut, "This is made up by the system."), leftOut),
            .. Enumerable.Repeat(new ScanIssue("/data/closed", IssueReason.ReadError, "No answer."), unread),
        ]));
        var overview = Assert.IsType<OverviewPage>(_shell.Page);
        Assert.Equal((unread, unread + leftOut > 0, text, false), (overview.IssueCount, overview.HasIssues, overview.IssueText, overview.IsIncomplete));
        if (title is null)
            return;

        overview.ShowIssues();
        var page = Assert.IsType<IssuesPage>(_shell.Page);
        Assert.Equal((title, unread + leftOut), (page.Title, page.Rows.Count));
        Assert.Equal((unread > 0, leftOut > 0), (page.Explanation.Contains("missing from all totals"), page.Explanation.Contains("nothing is missing because of it")));
        // what is missing comes first
        Assert.Equal(unread > 0, page.Rows[0].Path == "/data/closed");
        Assert.Equal(leftOut, page.Rows.Count(row => row is { Path: "/proc", Reason: "Left out on purpose. This is made up by the system." }));
    }

    [AvaloniaTheory]
    [InlineData(false, false, "Left out", "Everything was read. 1 item left out on purpose.")]
    [InlineData(true, false, "Not readable", "Nothing failed until the scan was cancelled. What comes after that is not known. 1 item left out on purpose.")]
    [InlineData(false, true, "Not readable", "Some sizes are unknown. 1 item left out on purpose.")]
    public void Card_is_only_about_places_left_out_when_nothing_is_missing(bool cancelled, bool incomplete, string title, string text)
    {
        var tree = new FileTree("/");
        tree.AddChildren(FileTree.Root, [new("a", 0, 0, 1, EntryFlags.Folder | (incomplete ? EntryFlags.Unreadable : 0))]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree, mode: AccessMode.Root, cancelled: cancelled, issues: [new("/proc", IssueReason.LeftOut, "This is made up by the system.")]));
        var overview = Assert.IsType<OverviewPage>(_shell.Page);
        Assert.Equal((incomplete, title, text), (overview.IsIncomplete, overview.IssueTitle, overview.IssueText));
    }

    [AvaloniaFact]
    public async Task Overview_adds_up_and_leads_to_the_unreadable_items()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var overview = (OverviewPage)_shell.Page;
        await overview.Loaded;
        var tree = _shell.Scan!.Tree;

        Assert.Equal(tree.Size(FileTree.Root), overview.Total);
        Assert.InRange(overview.HiddenSize, overview.Attributes.Max(row => row.Size), overview.Total);
        Assert.Equal(2, overview.IssueCount);
        Assert.Equal(tree.FileCount(FileTree.Root), TreeQueries.ByCategory(tree, EntryFilter.Everything).Sum(row => row.Files));
        Assert.Equal(overview.Total, overview.Types.Sum(row => row.Size));

        overview.ShowIssues();
        var issues = Assert.IsType<IssuesPage>(_shell.Page);
        Assert.Contains(issues.Rows, row => row is { Path: @"S:\Recovery", Reason: "Access denied" });

        Assert.True(_shell.Back());
        Assert.Same(overview, _shell.Page);
        Assert.True(_shell.Back());
        Assert.Same(Start, _shell.Page);
        Assert.False(_shell.Back());
    }

    [AvaloniaTheory]
    [InlineData(1500, 2500, true, "Used on the drive but not found. File system data")]
    // files that were deleted during the scan
    [InlineData(4500, 0, true, "Used on the drive but not found. File system data")]
    [InlineData(1500, 0, false, "can't tell sizes on disk")]
    public void Overview_shows_what_the_drive_uses_beyond_the_files(long found, long unaccounted, bool hasSizeOnDisk, string text)
    {
        var tree = new FileTree(SamplePlatform.Drive);
        tree.AddChildren(FileTree.Root, [new NewEntry("file", 900, found, 1, EntryFlags.None)]);
        tree.Complete();

        _shell.Use(new OpenScan(new ScanResult
        {
            Tree = tree, Mode = AccessMode.Full, Issues = [], Usage = new DriveUsage(Total: 10_000, Free: 6000),
            FoundOnDisk = found, HasSizeOnDisk = hasSizeOnDisk, StartedAt = DateTimeOffset.Now, Duration = TimeSpan.Zero,
        }, "Sample"));

        var overview = _shell.Tabs.Select(tab => tab.Page).OfType<OverviewPage>().Single();
        Assert.Equal((unaccounted, hasSizeOnDisk), (overview.Unaccounted, overview.KnowsUnaccounted));
        Assert.Contains(text, overview.UnaccountedText);
    }

    [AvaloniaFact]
    public async Task Saved_scan_can_be_opened_again_and_is_marked_as_saved()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        await ((OverviewPage)_shell.Page).Save();
        await Start.RefreshAsync();
        var total = _shell.Scan!.Tree.Size(FileTree.Root);

        await Assert.Single(Start.Saved).Open();

        Assert.NotNull(_shell.Scan!.SavedAt);
        Assert.Equal(total, _shell.Scan.Tree.Size(FileTree.Root));
        Assert.False(((OverviewPage)_shell.Page).CanScanAgain);
    }

    [AvaloniaFact]
    public async Task Saved_scans_are_called_by_their_place_and_date()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive (S:)", AccessMode.Standard);
        var date = Texts.Date(_shell.Scan!.Result.StartedAt);
        await ((OverviewPage)_shell.Page).Save();
        // neither the name nor the date of the file says anything about the scan
        var file = Assert.Single(_shell.SavedScans.List());
        file.MoveTo(Path.Combine(file.DirectoryName!, "my copy.sukod"));
        file.LastWriteTime = DateTime.Now.AddDays(-3);
        await File.WriteAllTextAsync(Path.Combine(file.DirectoryName!, "broken.sukod"), "something else");
        await Start.RefreshAsync();

        var (broken, saved) = (Start.Saved[0], Start.Saved[1]);
        Assert.Equal(("System drive (S:)", $"{date}, {ByteSize.Format(file.Length)}"), (saved.Name, saved.Details));
        Assert.Equal(($"Open System drive (S:), {date}", $"Remove System drive (S:), {date}", $"Compare System drive (S:), {date}, with the open scan"),
            (saved.OpenLabel, saved.RemoveLabel, saved.CompareLabel));
        await saved.Open();
        Assert.Equal("System drive (S:)", _shell.Page.Title);

        // one that can't be read is still there to be removed
        Assert.Equal("broken", broken.Name);
        await broken.Open();
        Assert.Equal("broken couldn't be opened. This is not a saved scan.", _shell.Notice!.Text);
        var removing = broken.Remove();
        _shell.Dialog!.Yes();
        await removing;
        Assert.Same(Start.Saved[0].Name, Assert.Single(Start.Saved).Name);
        Assert.Equal("System drive (S:)", Start.Saved[0].Name);
    }

    [AvaloniaFact]
    public void Name_of_a_place_never_leads_out_of_the_folder_for_saved_scans()
    {
        var name = SavedScanFolder.FileName(new OpenScan(SavedScansTests.Result(new FileTree(@"S:\")), @"..\../C:\a:b"));
        Assert.DoesNotContain(name, c => c is '.' or '/' or '\\' or ':');
    }

    [AvaloniaTheory]
    [InlineData(412, 915, false)]
    [InlineData(360, 640, true)]
    [InlineData(800, 360, false)]
    [InlineData(1280, 800, false)]
    public async Task Items_that_could_not_be_read_look_like_other_files(int width, int height, bool dark)
    {
        var tree = new FileTree("/storage");
        var first = tree.AddChildren(FileTree.Root, [new("Closed", 0, 0, 0, EntryFlags.Folder | EntryFlags.Unreadable), new("Sample.bin", 0, 0, 0, EntryFlags.None),
            new("Shortcut", 0, 0, 0, EntryFlags.Link), new(string.Join(' ', Enumerable.Repeat("Family pictures", 8)), 0, 0, 0, EntryFlags.None)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree, issues:
            [.. Enumerable.Range(first, 4).Select(tree.FullPath).Append("/storage/Gone").Select(path => new ScanIssue(path, IssueReason.AccessDenied, ""))]));
        using var screen = new Screen(new MainView(_shell), width, height, dark);
        _shell.OpenSearch();
        var search = (SearchPage)_shell.Page;
        search.Text = "Sample.bin";
        await search.Loaded;
        screen.Capture();
        var usual = Assert.Single(Rows()).Bounds.Height;

        ((OverviewPage)_shell.Tabs[1].Page).ShowIssues();
        var shot = $"issues-{width}{(dark ? "-dark" : "")}";
        screen.Capture(shot);
        screen.CheckText(shot);
        screen.CheckNames(shot);
        screen.CheckRings(shot);
        var rows = Rows().ToList();
        Assert.Equal(["IconFolder", "IconFile", "IconLink", "IconFile", "IconWarning"], rows.Select(row => ((IssueRow)row.DataContext!).Icon));
        Assert.All(rows, row => Assert.NotNull(row.GetVisualDescendants().OfType<Icon>().Single().Data));
        Assert.All(rows.Where((_, i) => i != 3), row => Assert.Equal(usual, row.Bounds.Height));
        // the whole path can be read, however long it is
        var path = rows[3].GetVisualDescendants().OfType<TextBlock>().First();
        Assert.DoesNotContain(path.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.Equal(width < 1280, rows[3].Bounds.Height > usual);

        IEnumerable<ListBoxItem> Rows() => screen.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.DataContext is IssueRow or FileRow);
    }

    [AvaloniaFact]
    public async Task Only_a_message_about_something_done_goes_with_its_page()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        await ((OverviewPage)_shell.Page).Save();
        Assert.StartsWith("Scan saved.", _shell.Notice!.Text);
        _shell.Show(_shell.Page);
        Assert.NotNull(_shell.Notice);
        _shell.Show(_shell.Tabs[2].Page);
        Assert.Null(_shell.Notice);

        await _shell.RunAsync(new Work("Saving"), () => throw new IOException("The disk is full."), "This couldn't be written.");
        _shell.Show(_shell.Tabs[1].Page);
        Assert.Equal("This couldn't be written. The disk is full.", _shell.Notice!.Text);
    }

    [AvaloniaFact]
    public async Task Damaged_saved_scan_gives_a_plain_message()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var page = _shell.Page;
        using var saved = new MemoryStream();
        await SavedScans.SaveAsync(_shell.Scan!.Result, saved, CancellationToken.None);
        var bytes = saved.ToArray();
        bytes[bytes.Length / 2] ^= 0xFF;
        await Start.OpenAsync(() => Task.FromResult<Stream>(new MemoryStream(bytes)), "Old scan", null);

        Assert.Same(page, _shell.Page);
        Assert.Equal("Old scan couldn't be opened. The saved scan is damaged.", _shell.Notice!.Text);
    }

    [Theory]
    [InlineData(IssueReason.AccessDenied, "Access denied")]
    [InlineData(IssueReason.ReadError, "Read error. The file has an invalid date.")]
    public void System_text_is_shown_only_when_it_adds_something(IssueReason reason, string shown) =>
        Assert.Equal(shown, Texts.Reason(new ScanIssue("a", reason, "The file has an invalid date.")));

    [AvaloniaFact]
    public void Reduced_effects_are_remembered()
    {
        _shell.Settings.ReduceEffects = true;
        Assert.True(new Shell(_platform).Settings.ReduceEffects);
        _shell.Settings.ReduceEffects = false;
        Assert.False(new Shell(_platform).Settings.ReduceEffects);
    }
}
