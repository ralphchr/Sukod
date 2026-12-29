using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class DeleteFlowTests : IDisposable
{
    private readonly ManualResetEventSlim _gate = new(true);
    private readonly SamplePlatform _platform;
    private readonly Shell _shell;

    public DeleteFlowTests()
    {
        _platform = new SamplePlatform { Files = new SampleDrive { Gate = _gate } };
        _shell = new Shell(_platform);
    }

    public void Dispose()
    {
        _platform.Dispose();
        _gate.Dispose();
    }

    [AvaloniaFact]
    public async Task Deleting_asks_first_and_updates_every_page()
    {
        var page = await ScanAsync();
        var total = page.Tree.Size(FileTree.Root);
        var cloud = Row(page, "Cloud files");
        var size = page.Tree.Size(cloud.Index);

        var deleting = page.DeleteAsync([cloud, Row(page, "Windows")]);
        var question = await QuestionAsync();
        Assert.Contains("Goes to the Recycle Bin.", question.Text);
        Assert.Contains(question.Notes, note => note.Contains($"online only: {page.Tree.FileCount(cloud.Index)}, {ByteSize.Format(size)}. Deleting them here also removes them online"));
        Assert.Equal(["S:\\Cloud files", $"S:\\Windows\nStays. {Texts.Block(DeletionBlock.SystemFolder)}"], question.Items);
        question.No();
        await deleting;
        Assert.Contains(cloud, page.Rows);

        deleting = page.DeleteAsync([cloud, Row(page, "Windows")]);
        await AgreeAsync();
        await deleting;

        Assert.DoesNotContain(cloud, page.Rows);
        Assert.Contains(page.Rows, row => row.Name == "Windows");
        Assert.Equal(total - size, page.Tree.Size(FileTree.Root));
        Assert.Contains("1 item deleted", _shell.Notice!.Text);
        Assert.True(_shell.IsFree);
    }

    [AvaloniaFact]
    public async Task Page_behind_a_question_only_gets_darker()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var before = Colours();

        var deleting = page.DeleteAsync([Row(page, "Music")]);
        await QuestionAsync();
        screen.Settle();
        Assert.Equal(before, Colours());
        // it would only say that the question waits for its answer
        Assert.False(screen.Window.GetVisualDescendants().OfType<Glass>().Single(panel => panel.Name == "Running").IsEffectivelyVisible);
        _shell.Dialog!.No();
        await deleting;

        string[] Colours() => screen.Window.GetVisualDescendants().OfType<ListBoxItem>().SelectMany(row => row.GetVisualDescendants())
            .OfType<TextBlock>().Select(text => $"{text.Text} {text.Foreground}").ToArray();
    }

    [AvaloniaFact]
    public async Task Odd_names_cannot_change_what_the_button_and_the_question_say()
    {
        const string name = "photo\u202Egnp\u2028is safe\u2029\n.exe", shown = "photo\uFFFDgnp\uFFFDis safe\uFFFD\uFFFD.exe";
        var tree = new FileTree(SamplePlatform.Drive);
        var plain = tree.AddChildren(FileTree.Root, [new("photo.png", 9000, 9000, 1, 0), new(name, 3000, 3000, 1, 0)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        _shell.Show(page);
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<RowList>().Single();
        var delete = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete" });
        list.SelectedIndex = 0;
        screen.Settle();
        var usual = delete.Bounds.Height;
        list.SelectedIndex = 1;
        screen.Settle();
        Assert.Equal(($"Delete {shown}", usual), (page.DeleteText, delete.Bounds.Height));

        _platform.Files.FitsInBin = _ => false;
        var deleting = page.DeleteAsync([page.Rows[1]]);
        var question = await QuestionAsync();
        Assert.Equal($"{shown}, {ByteSize.Format(3000)}. This can't go to the Recycle Bin and is deleted for good.", question.Text);
        Assert.Equal([@"S:\" + shown], question.Items);
        await AgreeAsync();
        question = await QuestionAsync();
        Assert.Equal([@"S:\" + shown], question.Items);
        question.No();
        await deleting;

        page.LookAt(FileTree.Root, plain + 1);
        page.View = FolderView.Map;
        page.Marked = plain + 1;
        Assert.Equal(($"Marked: {shown}", $"Delete {shown}"), (page.MarkedText, page.DeleteText));
        var row = new FileRow(_shell.Scan!, plain + 1);
        Assert.Equal($"Delete {shown}", new FileList(_shell, _shell.Scan!) { Rows = [row], SelectedCount = 1, OnlyRow = row }.DeleteText);
        // the real name is still the one that is used
        Assert.Equal(@"S:\" + name, tree.FullPath(plain + 1));
    }

    [Fact]
    public void Only_characters_that_change_the_rest_of_a_text_are_replaced()
    {
        int[] odd = [.. Enumerable.Range(0, 0x20), .. Enumerable.Range(0x7F, 0x21), 0x061C, 0x200E, 0x200F, .. Enumerable.Range(0x2028, 7), .. Enumerable.Range(0x2066, 4)];
        Assert.All(odd, code => Assert.Equal("a\uFFFDb", Texts.Name($"a{(char)code}b")));
        const string usual = "Été 2026 – 写真 صورة 👩‍👧.jpg";
        Assert.Equal(usual, Texts.Name(usual));
    }

    [AvaloniaFact]
    public async Task List_of_what_failed_stays_until_it_is_closed_or_replaced()
    {
        _platform.Files.Locked = @"S:\Readme.txt";
        var page = await ScanAsync();
        var deleting = page.DeleteAsync([Row(page, "Readme.txt")]);
        await AgreeAsync();
        await deleting;
        var failure = _shell.Notice;
        Assert.Contains("1 file couldn't be deleted.", failure!.Text);

        await CancelAsync();
        Assert.Same(failure, _shell.Notice);
        // also when a reason for waiting was there for a while
        await CancelAsync(() => page.DeleteAsync([Row(page, "Photos")]));
        Assert.Same(failure, _shell.Notice);
        await CancelAsync(() =>
        {
            _shell.DismissNotice();
            return Task.CompletedTask;
        });
        Assert.Null(_shell.Notice);

        // the reason for waiting only covers it, whether it is closed or ends with the scan
        _shell.Notice = failure;
        foreach (var closes in new[] { true, false })
        {
            _gate.Reset();
            var scan = _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
            Assert.Same(failure, _shell.Notice);
            await page.DeleteAsync([Row(page, "Music")]);
            await page.DeleteAsync([Row(page, "Music")]);
            Assert.Equal("This has to wait until the scan has ended.", _shell.Notice!.Text);
            if (closes)
            {
                _shell.DismissNotice();
                Assert.Same(failure, _shell.Notice);
            }

            _gate.Set();
            await scan;
            Assert.Same(failure, _shell.Notice);
        }

        page = (FoldersPage)_shell.Tabs[2].Page;
        await page.Loaded;
        deleting = page.DeleteAsync([Row(page, "Music")]);
        await AgreeAsync();
        await deleting;
        Assert.StartsWith("1 item deleted.", _shell.Notice!.Text);
        Assert.True(_shell.Notice.IsDone);
        await CancelAsync();
        Assert.Null(_shell.Notice);

        async Task CancelAsync(Func<Task>? meanwhile = null)
        {
            var cancelled = page.DeleteAsync([Row(page, "Photos")]);
            var question = await QuestionAsync();
            await (meanwhile?.Invoke() ?? Task.CompletedTask);
            question.No();
            await cancelled;
        }
    }

    [AvaloniaFact]
    public async Task Permanent_items_are_named_and_need_a_second_yes()
    {
        _platform.Files.FitsInBin = path => path != @"S:\Music";
        var page = await ScanAsync();
        var music = Row(page, "Music");
        TreeRow[] selected = [music, Row(page, "Photos"), Row(page, "Games")];

        var deleting = page.DeleteAsync(selected);
        var first = await QuestionAsync();
        Assert.EndsWith("To the Recycle Bin: 2 items. Deleted for good: 1 item.", first.Text);
        // only what differs from the rest says so
        Assert.Equal(["S:\\Music\nDeleted for good", @"S:\Photos", @"S:\Games"], first.Items.Take(1).Concat(first.Items.Skip(1).OrderDescending()));
        await AgreeAsync();
        var second = await QuestionAsync();
        Assert.True(second.IsDangerous);
        Assert.Equal([@"S:\Music"], second.Items);
        second.No();
        await deleting;
        Assert.All(selected, row => Assert.Contains(row, page.Rows));

        deleting = page.DeleteAsync([music]);
        await AgreeAsync();
        await AgreeAsync();
        await deleting;
        Assert.DoesNotContain(music, page.Rows);
        Assert.Contains("freed", _shell.Notice!.Text);
    }

    [AvaloniaFact]
    public async Task Two_quick_clicks_never_delete_for_good()
    {
        _platform.Files.HasRecycleBin = false;
        var page = await ScanAsync();
        var music = Row(page, "Music");
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var deleting = page.DeleteAsync([music]);
        await QuestionAsync();
        screen.Settle();
        var (first, danger) = (Button("Yes"), Button("YesForGood"));
        Assert.False(danger.IsVisible);
        var firstArea = AreaOf(first);

        Click(screen.PointIn(first));
        var second = await QuestionAsync();
        var shown = Stopwatch.StartNew();
        screen.Settle();
        Assert.True(second.IsDangerous);
        Assert.False(first.IsVisible);
        Assert.False(danger.IsEffectivelyEnabled);
        Assert.False(AreaOf(danger).Intersects(firstArea));
        Assert.Same(Button("No"), screen.Window.FocusManager.GetFocusedElement());
        Click(AreaOf(danger).Center);
        Assert.False(danger.Focus());
        second.Yes();
        Assert.False(second.Answer.IsCompleted);
        Click(firstArea.Center);
        Assert.True(shown.Elapsed < TimeSpan.FromSeconds(1), "too slow to prove anything");
        if (second.Answer.IsCompleted)
            Assert.False(await second.Answer);
        else
            second.No();
        await deleting;
        Assert.Contains(music, page.Rows);

        // with a second of thought it works
        deleting = page.DeleteAsync([music]);
        await AgreeAsync();
        second = await QuestionAsync();
        await Wait.UntilAsync(() => second.IsUnlocked);
        screen.Settle();
        Click(screen.PointIn(danger));
        await deleting;
        Assert.DoesNotContain(music, page.Rows);

        Button Button(string name) => screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
        Rect AreaOf(Button button) => new Rect(button.Bounds.Size).TransformToAABB(button.TransformToVisual(screen.Window)!.Value);
        void Click(Point at)
        {
            screen.Window.MouseDown(at, MouseButton.Left);
            screen.Window.MouseUp(at, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task Nothing_else_starts_until_a_deletion_has_ended()
    {
        var page = await ScanAsync();
        var overview = (OverviewPage)_shell.Tabs[1].Page;
        await overview.Save();
        await _shell.Start.RefreshAsync();
        var (tree, scan) = (page.Tree, _shell.Scan);
        var (music, games) = (Row(page, "Music"), Row(page, "Games"));
        var left = tree.Size(FileTree.Root) - tree.Size(music.Index);
        using var screen = new Screen(new MainView(_shell), 1280, 820);

        _gate.Reset();
        var deleting = page.DeleteAsync([music]);
        await AgreeAsync();
        await Wait.UntilAsync(() => _shell.Work is { Text: "Deleting 1 item" });

        _shell.Notice = null;
        foreach (var start in new[] { () => page.DeleteAsync([games]), overview.ScanAgain, overview.Save, _shell.Start.Saved[0].Open })
        {
            await start();
            Assert.StartsWith("Deleting 1 item. ", _shell.Notice!.Text);
            Assert.Null(_shell.Dialog);
            Assert.Same(scan, _shell.Scan);
            _shell.DismissNotice();
        }

        // looking around works, and the stop button comes along
        foreach (var tab in _shell.Tabs.ToArray())
        {
            _shell.Show(tab.Page);
            screen.Settle();
            var stop = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { IsEffectivelyVisible: true, Content: "Stop" });
            Assert.True(stop.IsEffectivelyEnabled);
            Assert.All(screen.Window.GetVisualDescendants().OfType<Control>().Where(control => control.Classes.Contains("waits")),
                control => Assert.False(control.IsEffectivelyEnabled));
        }

        // removing a saved scan asks a question, which would never open now
        _shell.Show(_shell.Start);
        screen.Settle();
        var remove = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button)?.StartsWith("Remove ") == true);
        Assert.False(remove.IsEffectivelyEnabled);

        _gate.Set();
        await deleting;
        screen.Settle();
        Assert.True(remove.IsEffectivelyEnabled);
        Assert.True(_shell.IsFree);
        Assert.Equal(left, tree.Size(FileTree.Root));
        Assert.Contains(games, page.Rows);
        await page.DeleteAsync([]);
        Assert.Null(_shell.Dialog);
    }

    [AvaloniaFact]
    public async Task Stopping_ends_the_deletion_with_an_honest_report()
    {
        var page = await ScanAsync();
        _gate.Reset();
        var deleting = page.DeleteAsync([Row(page, "Music"), Row(page, "Games")]);
        await AgreeAsync();
        await Wait.UntilAsync(() => _shell.Work is { Text: "Deleting 2 items" });

        _shell.Work!.Stop();
        await deleting;

        Assert.StartsWith("Stopped. 0 items deleted.", _shell.Notice!.Text);
        Assert.True(_shell.IsFree);
        Assert.Contains(page.Rows, row => row.Name == "Music");
    }

    [AvaloniaFact]
    public async Task Window_waits_for_the_running_item_before_it_closes()
    {
        var page = await ScanAsync();
        using var recycling = new ManualResetEventSlim();
        _platform.Files.Recycling = recycling;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var closed = false;
        screen.Window.Closed += (_, _) => closed = true;
        var deleting = page.DeleteAsync([Row(page, "Music"), Row(page, "Games")]);
        await AgreeAsync();
        await Wait.UntilAsync(() => _shell.Work is { Text: "Deleting 2 items" } && _platform.Files.IsRecycling);

        screen.Window.Close();
        screen.Window.Close();
        await Task.Delay(100);
        Assert.False(closed);
        Assert.StartsWith("Stopping, then Sukod closes. ", _shell.Work!.Text);

        recycling.Set();
        await deleting;
        await Wait.UntilAsync(() => closed);
        // the item that was running is complete, the next one was never touched
        Assert.DoesNotContain(page.Rows, row => row.Name == "Music");
        Assert.Contains(page.Rows, row => row.Name == "Games");
        Assert.StartsWith("Stopped. 1 item deleted.", _shell.Notice!.Text);
    }

    [AvaloniaFact]
    public async Task Window_closes_at_once_while_a_question_is_open()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var closed = false;
        screen.Window.Closed += (_, _) => closed = true;
        var deleting = page.DeleteAsync([Row(page, "Music")]);
        await QuestionAsync();

        screen.Window.Close();
        await deleting;
        await Wait.UntilAsync(() => closed);
        Assert.Contains(page.Rows, row => row.Name == "Music");
    }

    [AvaloniaFact]
    public async Task Second_close_leaves_a_step_behind_that_never_ends()
    {
        var page = await ScanAsync();
        using var recycling = new ManualResetEventSlim();
        _platform.Files.Recycling = recycling;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var closed = false;
        screen.Window.Closed += (_, _) => closed = true;
        var deleting = page.DeleteAsync([Row(page, "Music")]);
        await AgreeAsync();
        await Wait.UntilAsync(() => _platform.Files.IsRecycling);

        screen.Window.Close();
        Assert.False(closed);
        Assert.Contains("After 5 seconds you can close it again to end at once, but that may cut off the item in progress.", _shell.Work!.Text);
        await Task.Delay(Shell.CloseAnyway + TimeSpan.FromMilliseconds(50));
        Assert.False(closed);
        screen.Window.Close();
        Assert.True(closed);

        recycling.Set();
        await deleting;
    }

    [AvaloniaFact]
    public async Task Closing_during_a_save_leaves_no_half_file()
    {
        await ScanAsync();
        var target = Path.Combine(_platform.DataFolder, "export.csv");
        using var writing = new ManualResetEventSlim();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var closed = false;
        screen.Window.Closed += (_, _) => closed = true;
        var work = new Work("Exporting the scan") { FitsWithScan = true };
        var saving = _shell.RunAsync(work, () => Task.Run(() => WholeFile.WriteAsync(target, async output =>
        {
            await output.WriteAsync(new byte[1000]);
            writing.Wait(TimeSpan.FromSeconds(30));
            work.Token.ThrowIfCancellationRequested();
        })), "This couldn't be written.");
        await Wait.UntilAsync(() => Directory.EnumerateFiles(_platform.DataFolder, "export.csv*").Any());

        screen.Window.Close();
        await Task.Delay(100);
        Assert.False(closed);
        writing.Set();
        await saving;
        await Wait.UntilAsync(() => closed);
        Assert.Empty(Directory.EnumerateFiles(_platform.DataFolder, "export.csv*"));
    }

    [AvaloniaFact]
    public async Task Waiting_question_never_opens_once_the_window_is_closing()
    {
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        var closed = false;
        screen.Window.Closed += (_, _) => closed = true;
        var open = new Dialog("Remove this saved scan?", "", "Remove");
        var asking = _shell.AskAsync(open);
        var deleting = page.DeleteAsync([Row(page, "Music")]);
        await Wait.UntilAsync(() => _shell.Work is { Text: "Waiting for your answer" });
        Assert.Same(open, _shell.Dialog);

        screen.Window.Close();
        await Wait.UntilAsync(() => deleting.IsCompleted);
        Assert.False(await asking);
        await Wait.UntilAsync(() => closed);
        Assert.Null(_shell.Dialog);
        Assert.Contains(page.Rows, row => row.Name == "Music");

        // and the next question isn't blocked by the one that was left out
        asking = _shell.AskAsync(open = new Dialog("Remove this saved scan?", "", "Remove"));
        Assert.Same(open, _shell.Dialog);
        open.No();
        await asking;
    }

    [AvaloniaFact]
    public async Task Slow_check_can_be_stopped_and_never_replaces_an_open_question()
    {
        using var checking = new ManualResetEventSlim();
        _platform.Files.FitsInBin = _ => checking.Wait(TimeSpan.FromSeconds(30));
        var page = await ScanAsync();
        var music = Row(page, "Music");

        var deleting = page.DeleteAsync([music]);
        Assert.Equal("Checking 1 item", _shell.Work!.Text);
        _shell.Work!.Stop();
        await deleting;
        Assert.True(_shell.IsFree);
        Assert.Null(_shell.Dialog);

        // the reason for waiting goes away together with what it was about
        deleting = page.DeleteAsync([music]);
        await page.DeleteAsync([music]);
        Assert.StartsWith("Checking 1 item. ", _shell.Notice!.Text);
        _shell.Work!.Stop();
        await deleting;
        Assert.Null(_shell.Notice);

        deleting = page.DeleteAsync([music]);
        var other = new Dialog("Remove this saved scan?", "", "Remove");
        var asking = _shell.AskAsync(other);
        checking.Set();
        await Wait.UntilAsync(() => _shell.Work is { Text: "Waiting for your answer" });
        Assert.Same(other, _shell.Dialog);
        other.Yes();
        Assert.True(await asking);
        var question = await QuestionAsync();
        Assert.Equal(("Delete", false), (question.Confirm, question.IsDangerous));
        // it opened where the other one just was
        Assert.False(question.IsUnlocked);
        question.Yes();
        Assert.False(question.Answer.IsCompleted);
        _shell.Back();
        await deleting;
        Assert.Contains(music, page.Rows);
    }

    [AvaloniaFact]
    public async Task Failed_deletion_says_so_and_nothing_stays_blocked()
    {
        var page = await ScanAsync();
        var deleting = page.DeleteAsync([Row(page, "Music")]);
        await QuestionAsync();
        _platform.Failure = new InvalidOperationException("No access.");
        await AgreeAsync();
        await deleting;

        Assert.Equal("The deletion stopped because of an error. Scan again to see what is left. No access.", _shell.Notice!.Text);
        Assert.True(_shell.IsFree);
    }

    [AvaloniaFact]
    public async Task What_could_not_be_deleted_is_listed()
    {
        _platform.Files.Locked = @"S:\Readme.txt";
        var page = await ScanAsync();

        var deleting = page.DeleteAsync([Row(page, "Readme.txt")]);
        await AgreeAsync();
        await deleting;

        Assert.Contains("0 files deleted. 1 file couldn't be deleted.", _shell.Notice!.Text);
        _shell.Notice.Act();
        Assert.Equal(@"S:\Readme.txt", Assert.Single(Assert.IsType<IssuesPage>(_shell.Page).Rows).Path);
        Assert.Contains(page.Rows, row => row.Name == "Readme.txt");
    }

    [AvaloniaFact]
    public async Task Summary_tells_recycled_freed_lost_and_kept_apart()
    {
        var tree = (await ScanAsync()).Tree;
        var report = new DeletionReport(
            [1, 2], [new(tree.FullPath(1), IssueReason.ReadError, "Not in the bin."), new(tree.FullPath(3), IssueReason.InUse, "Open.")],
            1 << 20, 1 << 30, true);
        Assert.Equal("Stopped. 1 item deleted. 1.0 MB freed. 1.0 GB moved to the Recycle Bin. Empty it to free the space. "
            + "Gone, but not in the Recycle Bin: 1 item. 1 item couldn't be deleted.", DeleteFlow.Summary(tree, report, false));
    }

    [AvaloniaFact]
    public async Task Only_blocked_items_leave_nothing_to_confirm()
    {
        var page = await ScanAsync();
        var deleting = page.DeleteAsync([Row(page, "pagefile.sys"), Row(page, "Recovery")]);
        var answer = await QuestionAsync();
        Assert.False(answer.CanConfirm);
        Assert.Equal(2, answer.Items.Count);
        answer.No();
        await deleting;
    }

    [AvaloniaFact]
    public async Task Synced_folders_are_read_once_and_mentioned()
    {
        _platform.Synced = [@"s:\MUSIC\Music part 1", @"S:\Documents"];
        var page = await ScanAsync();

        var deleting = page.DeleteAsync([Row(page, "Music"), Row(page, "Documents"), Row(page, "Games")]);
        var question = await QuestionAsync();
        Assert.Contains("Part of this is in a synced folder. Deleting it here also removes it online.", question.Notes);
        Assert.Equal(1, _platform.SyncedReads);
        question.No();
        await deleting;

        deleting = page.DeleteAsync([Row(page, "Games")]);
        question = await QuestionAsync();
        Assert.DoesNotContain(question.Notes, note => note.Contains("sync"));
        question.No();
        await deleting;
    }

    [Theory]
    [InlineData(@"X:\", @"X:\Sync", @"x:\SYNC\inside", true)]
    [InlineData(@"X:\", @"X:\Sync", @"X:\Sync", true)]
    [InlineData(@"X:\", @"X:\Sync2", @"X:\Sync", false)]
    [InlineData(@"X:\", @"X:\Sync", @"X:\Sync2", false)]
    [InlineData(@"X:\", @"X:\Sync", @"X:\", true)]
    [InlineData(@"X:\", @"X:\Sync", @"Y:\", false)]
    [InlineData("/storage", "/storage/Sync", "/storage/sync", false)]
    [InlineData("/storage", "/storage/Sync", "/storage", true)]
    public void Synced_folders_match_whole_names(string root, string item, string synced, bool touches)
    {
        var tree = new FileTree(root);
        var index = tree.AddChildren(FileTree.Root, [new NewEntry(item[(item.LastIndexOfAny(['\\', '/']) + 1)..], 0, 0, 0, EntryFlags.Folder)]);
        tree.Complete();
        Assert.Equal(item, tree.FullPath(index));

        Assert.Equal(touches, DeleteFlow.TouchesSyncedFolder(tree, [index], [@"Z:\Other", synced]));
        Assert.False(DeleteFlow.TouchesSyncedFolder(tree, [index], []));
    }

    [AvaloniaFact]
    public async Task Phone_never_mentions_a_bin_except_that_it_has_none()
    {
        _platform.Files.HasRecycleBin = false;
        var tree = new FileTree("/storage/emulated/0");
        var file = tree.AddChildren(FileTree.Root, [new NewEntry("Sample.bin", 5, 5, 0, EntryFlags.Hidden), new NewEntry("Copy.bin", 5, 5, 0, 0)]);
        tree.Complete();

        // these files don't exist, so this also gets to the texts about a failure
        var deleting = DeleteFlow.RunAsync(_shell, SamplePlatform.Scan(tree), [file, file + 1]);
        var first = await QuestionAsync();
        await AgreeAsync();
        var second = await QuestionAsync();
        await AgreeAsync();
        await deleting;
        _shell.Notice!.Act();
        var problems = Assert.IsType<IssuesPage>(_shell.Page);
        // a copy that went together with its duplicate is gone and a problem
        var report = new DeletionReport([file, file + 1], [new(tree.FullPath(file), IssueReason.ReadError, "It went too.")], 5, 0, true);
        Assert.Equal("Stopped. 1 file deleted. 5 B freed. Also gone: 1 file.", DeleteFlow.Summary(tree, report, true));

        Assert.EndsWith("This is deleted for good.", first.Text);
        Assert.StartsWith("Android has no Recycle Bin. 2 files will be gone at once", second.Text);
        Assert.All(
            [first.Title, first.Text, .. first.Notes, .. first.Items, second.Title, second.Text.Replace("Android has no Recycle Bin.", ""), .. second.Items,
                problems.Title, .. problems.Rows.Select(row => row.ToString())],
            text => Assert.DoesNotContain("Recycle Bin", text));
    }

    [Theory]
    [InlineData(0, true, "1 item will be gone at once")]
    [InlineData(7, true, "7 files will be gone at once")]
    [InlineData(0, false, "1 item will be gone at once")]
    public void Empty_folder_is_not_called_zero_files(int files, bool isAndroid, string text)
    {
        var plan = new DeletionPlan([1], [], [1], files, 0, 0, 0, 0, 0, 0);
        Assert.Contains(text, DeleteFlow.PermanentText(plan, false, isAndroid));
    }

    [AvaloniaTheory]
    [InlineData(1280, 600)]
    [InlineData(915, 412)]
    [InlineData(360, 640)]
    public async Task Long_question_scrolls_and_its_buttons_stay_visible(int width, int height)
    {
        _platform.Files.FitsInBin = path => path.Contains("Photos");
        _platform.Synced = [@"S:\Documents"];
        var page = await ScanAsync();
        await page.OpenAsync(Row(page, "Projects"));
        using var screen = new Screen(new MainView(_shell), width, height);
        var deleting = page.DeleteAsync(page.Rows);

        foreach (var name in new[] { "question-long", "question-for-good" })
        {
            var question = await QuestionAsync();
            Assert.Equal(name == "question-for-good", question.IsDangerous);
            await Wait.UntilAsync(() => question.IsUnlocked);
            screen.Capture($"{name}-{width}");
            screen.CheckFits("answers");
            var details = screen.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Details");
            var scrolls = details.Extent.Height > details.Viewport.Height;
            Assert.True(details.Viewport.Height > 100 && (scrolls || question.IsDangerous), $"{name} shows {details.Viewport} of {details.Extent}");

            // the list can be reached and moved with the keyboard
            for (var i = 0; i < 4 && !details.IsFocused; i++)
                screen.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Equal(scrolls, details.IsFocused);
            screen.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            screen.Settle();
            Assert.Equal(scrolls, details.Offset.Y > 0);
            question.Yes();
        }

        await deleting;
    }

    [AvaloniaTheory]
    [InlineData(new[] { 1 }, "0 B", "1 file, 10.0 GB, may have another name and is not in this size. Without one, it is gone too.")]
    // of these two films nobody can tell which names belong together, so one can really be gone
    [InlineData(new[] { 1, 2 }, "0 B", "2 files, 20.0 GB, may have another name and are not in this size. Any without one are gone too.")]
    [InlineData(new[] { 1, 2, 3, 4 }, "20.0 GB", null)]
    public async Task Linked_files_that_are_not_in_the_total_are_named(int[] marked, string size, string? note)
    {
        var tree = new FileTree(SamplePlatform.Drive);
        tree.AddChildren(FileTree.Root, [.. new[] { "film", "film again", "other film", "other film again" }.Select((name, i) =>
            new NewEntry(name, 10L << 30, 10L << 30, 1000, i % 2 == 0 ? EntryFlags.HardLinked : EntryFlags.HardLinkCopy))]);
        tree.Complete();
        var scan = new OpenScan(new ScanResult
        {
            Tree = tree, Mode = AccessMode.Full, Issues = [], HasSizeOnDisk = true, FoundOnDisk = 0, StartedAt = DateTimeOffset.Now, Duration = TimeSpan.Zero,
        }, "Sample");
        _shell.Use(scan);

        var deleting = DeleteFlow.RunAsync(_shell, scan, marked);
        var question = await QuestionAsync();
        Assert.Contains($", {size}", question.Text);
        Assert.Equal(note is null ? [] : [note], question.Notes);
        question.No();
        await deleting;
    }

    [AvaloniaTheory]
    [InlineData(FolderView.Map)]
    [InlineData(FolderView.Ring)]
    public async Task Picture_deletes_only_what_it_shows_as_marked(FolderView view)
    {
        var page = await ScanAsync();
        var tree = page.Tree;
        _shell.Show(page);
        page.View = view;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        await Ready();
        var delete = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete" });
        await Refuses("nothing is marked");

        var (videos, photos) = (Row(page, "Videos").Index, Row(page, "Photos").Index);
        Item(photos).Focus();
        await Asks("Photos");

        // another folder: the old picture is still on screen
        Item(videos).Focus();
        Press(Key.Enter);
        await Refuses("the folder changes");
        await Ready();
        await Refuses("the new folder has no mark");
        Press(Key.Back);
        await Refuses("the folder changes back");
        await Ready();
        await Asks("Videos");

        // another filter
        Chart().Filter = new EntryFilter { MinSize = 1 };
        await Refuses("the filter changes");
        await Ready();
        await Asks("Videos");
        Chart().Filter = new EntryFilter { Text = "photos" };
        await Ready();
        await Refuses("the filter leaves out the mark");
        Chart().Filter = EntryFilter.Everything;
        await Ready();

        // another view, and back over the list, where other rows are marked
        Item(photos).Focus();
        page.View = view == FolderView.Map ? FolderView.Ring : FolderView.Map;
        await Refuses("the view changes");
        await Ready();
        await Asks("Photos");
        page.View = FolderView.List;
        screen.Settle();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal((null, 1), (page.Marked, page.SelectedCount));
        list.SelectAll();
        Assert.Equal(page.Rows.Count, page.SelectedCount);
        page.LookAt(FileTree.Root, photos);
        page.View = view;
        Assert.Equal(0, page.SelectedCount);
        await Refuses("the picture starts");
        await Ready();
        await Asks("Photos");

        // another page
        _shell.Show(_shell.Tabs[1].Page);
        screen.Settle();
        Assert.Null(page.Marked);
        await page.DeleteMarkedAsync();
        Assert.Null(_shell.Dialog);
        _shell.Show(page);
        await Ready();
        delete = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete" });
        await Asks("Photos");

        // for real
        Item(photos).Focus();
        Press(Key.Delete);
        await AgreeAsync();
        await Wait.UntilAsync(() => _shell.IsFree);
        Assert.True(tree.Has(photos, EntryFlags.Removed));
        await Refuses("the picture is made again");
        await Ready();
        Assert.Equal((FileTree.Root, null, null), (Chart().Folder, Chart().Selected, _shell.Scan!.Selected));
        Assert.DoesNotContain(Chart().GetVisualDescendants().OfType<ChartItem>(), item => item.Index == photos);
        Assert.True(Chart().IsKeyboardFocusWithin);
        await Refuses("the marked one is gone");

        EntryChart Chart() => screen.Window.GetVisualDescendants().OfType<EntryChart>().Single();

        ChartItem Item(int index) => Chart().GetVisualDescendants().OfType<ChartItem>().Single(item => !item.IsGroup && item.Index == index);

        // the key press of the test window would also finish the picture first
        void Press(Key key) => ((Interactive?)screen.Window.FocusManager!.GetFocusedElement() ?? Chart()).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

        async Task Ready()
        {
            for (var round = 0; round < 3; round++)
            {
                screen.Settle();
                await Chart().Ready;
            }

            screen.Settle();
        }

        async Task Refuses(string moment)
        {
            Assert.True(!page.HasSelection && page.MarkedText == "", $"Something is marked while {moment}.");
            Chart().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete });
            await page.DeleteMarkedAsync();
            Assert.True(_shell is { Dialog: null, IsFree: true }, $"Delete does something while {moment}.");
        }

        async Task Asks(string name)
        {
            Assert.Equal((true, $"Marked: {name}"), (delete.IsEffectivelyEnabled, page.MarkedText));
            Chart().Focus();
            Press(Key.Delete);
            var question = await QuestionAsync();
            Assert.StartsWith($"{name}, ", question.Text);
            question.No();
            await Wait.UntilAsync(() => _shell.IsFree);
            screen.Settle();
        }
    }

    [AvaloniaFact]
    public async Task Delete_is_reached_from_the_map_with_the_tab_key()
    {
        var page = await ScanAsync();
        _shell.Show(page);
        page.View = FolderView.Map;
        using var screen = new Screen(new MainView(_shell), 360, 700);
        for (var round = 0; round < 3; round++)
        {
            screen.Settle();
            await screen.Window.GetVisualDescendants().OfType<EntryChart>().Single().Ready;
        }

        screen.Settle();
        var photos = Row(page, "Photos").Index;
        screen.Window.GetVisualDescendants().OfType<ChartItem>().Single(item => !item.IsGroup && item.Index == photos).Focus();
        for (var i = 0; i < 20 && Focused() is not Button { Name: "Delete" }; i++)
            screen.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.Equal("Delete", Assert.IsType<Button>(Focused()).Name);
        Assert.Equal(photos, page.Marked);
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var question = await QuestionAsync();
        Assert.StartsWith("Photos, ", question.Text);
        question.No();
        await Wait.UntilAsync(() => _shell.IsFree);

        object? Focused() => screen.Window.FocusManager!.GetFocusedElement();
    }

    [AvaloniaFact]
    public async Task Group_in_a_picture_cannot_be_deleted_but_a_marked_entry_inside_it_can()
    {
        var page = await ScanAsync();
        var folder = page.Rows.Single(row => row.Name == ".cache").Index;
        _shell.Show(page);
        page.LookAt(folder);
        page.View = FolderView.Map;
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        await Ready();
        var chart = screen.Window.GetVisualDescendants().OfType<EntryChart>().Single();
        var items = chart.GetVisualDescendants().OfType<ChartItem>().ToList();
        var group = items.Single(item => item.IsGroup);
        var other = items.First(item => !item.IsGroup);

        other.Focus();
        Assert.Equal(other.Index, page.Marked);
        group.Focus();
        Assert.Equal((null, "", false), (page.Marked, page.MarkedText, page.HasSelection));
        screen.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.True(_shell is { Dialog: null, IsFree: true });

        // the smallest one has no place of its own; the row in the list marks it
        var small = TreeQueries.ChildrenBySize(page.Tree, folder)[^1];
        Assert.DoesNotContain(items, item => !item.IsGroup && item.Index == small);
        page.View = FolderView.List;
        page.LookAt(folder, small);
        page.View = FolderView.Map;
        await Ready();
        chart = screen.Window.GetVisualDescendants().OfType<EntryChart>().Single();
        var text = $"Marked: {page.Tree.Name(small)}";
        Assert.Equal((small, text), (page.Marked, page.MarkedText));

        // the picture's own line is about the pointer now, and the page still names the mark
        var tile = chart.GetVisualDescendants().OfType<ChartItem>().First(item => !item.IsGroup);
        screen.Window.MouseMove(tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), screen.Window)!.Value);
        screen.Capture("folders-map-group");
        Assert.Contains(tile.Description, Texts());
        Assert.Contains(text, Texts());
        Assert.Equal($"Delete {page.Tree.Name(small)}", page.DeleteText);

        screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "Delete" }).Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await AgreeAsync();
        await Wait.UntilAsync(() => _shell.IsFree);
        Assert.True(page.Tree.Has(small, EntryFlags.Removed));
        Assert.False(page.Tree.Has(folder, EntryFlags.Removed));
        await Ready();
        Assert.Equal((folder, null, ""), (chart.Folder, page.Marked, page.MarkedText));

        IEnumerable<string?> Texts() => screen.Window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text);

        async Task Ready()
        {
            for (var round = 0; round < 3; round++)
            {
                screen.Settle();
                await screen.Window.GetVisualDescendants().OfType<EntryChart>().Single().Ready;
            }

            screen.Settle();
        }
    }

    private static TreeRow Row(FoldersPage page, string name) => page.Rows.Single(row => row.Name == name);

    private async Task<FoldersPage> ScanAsync()
    {
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var page = Assert.IsType<FoldersPage>(_shell.Tabs[2].Page);
        await page.Loaded;
        _shell.Show(page);
        return page;
    }

    /// <summary>Waits for the next question that is still open.</summary>
    private async Task<Dialog> QuestionAsync()
    {
        await Wait.UntilAsync(() => _shell.Dialog is { Answer.IsCompleted: false });
        return _shell.Dialog!;
    }

    private async Task AgreeAsync()
    {
        var question = await QuestionAsync();
        await Wait.UntilAsync(() => question.IsUnlocked);
        question.Yes();
    }
}
