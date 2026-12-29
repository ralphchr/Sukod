using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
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

public sealed class DuplicatesTests : IDisposable
{
    private const long MB = 1 << 20;

    private readonly SamplePlatform _sample = new();
    private readonly FakeDisk _disk = new();
    private readonly Shell _shell;
    private Action? _whileChecking;
    private Action? _afterComparing;

    public DuplicatesTests()
    {
        // all files are on the fake disk, everything else comes from the sample
        _shell = new Shell(Fake.Of<IPlatform>((name, arguments) => name switch
        {
            "CreateLister" or "get_Remover" => _disk,
            // read after the files were compared, right before the groups are made ready
            "get_ProtectedPaths" => Protected(),
            // read right before the question
            "get_SyncedFolders" => Synced(),
            _ => typeof(IPlatform).GetMethod(name)!.Invoke(_sample, arguments),
        }));
    }

    public void Dispose() => _sample.Dispose();

    private ProtectedPaths Protected()
    {
        _afterComparing?.Invoke();
        return new([$@"{FakeDisk.Root}\Windows"], [])
        {
            ProgramFolders = [$@"{FakeDisk.Root}\Program Files", $@"{FakeDisk.Root}\Users\*\AppData", $@"{FakeDisk.Root}\Android"],
        };
    }

    private string[] Synced()
    {
        _whileChecking?.Invoke();
        return [];
    }

    [AvaloniaFact]
    public async Task Lists_the_groups_that_free_the_most_space_first()
    {
        Copies("small", 3, 1000);
        Copies("big", 2, 5000);
        // three copies, but only one can go
        Copies(@"Windows\system", 2, 4000);
        _disk.File("copy of system", @"Windows\system", modified: 5, size: 4000);
        _disk.File("alone", "alone");
        var page = await SearchAsync();

        Assert.Equal(["2 copies of 4.9 KB", "3 copies of 3.9 KB", "3 copies of 1000 B"], Groups(page).Select(group => group.Name));
        Assert.Equal([5000, 4000, 2000], Groups(page).Select(group => group.CanFree));
        Assert.Equal((11000, "8 files in 3 groups, 10.7 KB can be freed", ""), (page.CanFree, page.Summary, page.Note));
        Assert.Equal(["copy of system", "system 1", "system 2"], Files(page).Skip(2).Take(3).Select(copy => copy.File.Name).Order());
        Assert.Equal((0, "Delete"), (page.MarkedCount, page.DeleteText));
        Assert.True(_shell.IsFree);
    }

    [AvaloniaFact]
    public async Task At_least_one_copy_always_stays_also_when_marking_by_hand()
    {
        Copies("photo", 3, 1000);
        var page = await SearchAsync();
        var files = Files(page);

        files[0].Mark = files[2].Mark = true;
        Assert.Equal([true, false, true], files.Select(copy => copy.IsMarked));
        Assert.False(files[1].CanChange);
        Assert.Equal(("Stays", "It is the last copy."), (files[1].Badges[0].Text, files[1].Badges[0].Hint));
        Assert.StartsWith("Stays. It is the last copy., 3 copies of 1000 B, photo", files[1].Label);
        files[1].Mark = true;
        Assert.False(files[1].IsMarked);
        Assert.Equal((2, 2000, 1.0, "Delete 2 files, 2.0 KB"), (page.MarkedCount, page.MarkedSize, page.MarkedShare, page.DeleteText));

        files[0].Mark = false;
        files[1].Mark = true;
        Assert.Equal([false, true, true], files.Select(copy => copy.IsMarked));
        Assert.Empty(files[1].Badges);
        page.ClearMarks();
        Assert.Equal((0, false), (page.MarkedCount, page.HasMarks));
        Assert.All(files, copy => Assert.True(copy is { IsMarked: false, CanChange: true }));
    }

    [AvaloniaFact]
    public async Task Quick_choices_keep_the_newest_or_the_oldest()
    {
        _disk.File("middle", "a", modified: 200, size: 1000);
        _disk.File("oldest", "a", modified: 100, size: 1000);
        _disk.File("newest", "a", modified: 300, size: 1000);
        _disk.File("unknown", "a", modified: 0, size: 1000);
        // the system can remove its own copy, so that one is never enough
        _disk.File("user", "b", modified: 100, size: 900);
        _disk.File(@"Windows\system", "b", modified: 100, size: 900);
        _disk.File("no date 1", "c", modified: 0, size: 800);
        _disk.File("no date 2", "c", modified: 0, size: 800);
        var page = await SearchAsync();

        page.KeepNewest();
        Assert.Equal(["newest", "system", "user", "no date 1"], Files(page).Where(copy => !copy.IsMarked).Select(copy => copy.File.Name));
        page.KeepOldest();
        Assert.Equal(["oldest", "system", "user", "no date 1"], Files(page).Where(copy => !copy.IsMarked).Select(copy => copy.File.Name));
        Assert.Equal(4, page.MarkedCount);
    }

    [AvaloniaFact]
    public async Task System_files_and_files_that_free_nothing_are_never_offered()
    {
        Copies(@"Windows\only here", 2, 3000);
        _disk.File(@"Windows\shared.dll", "shared", size: 2000);
        _disk.File("shared.dll", "shared", size: 2000);
        // one file with two names, and a copy of it
        _disk.File("linked", "linked", size: 1000, id: 7);
        _disk.File("linked again", "linked", size: 1000, id: 7);
        _disk.File("not linked", "linked", size: 1000, id: 8);
        var page = await SearchAsync();

        Assert.Equal(["shared.dll", "shared.dll", "linked", "not linked"], Files(page).Select(copy => copy.File.Name));
        var (system, linked) = (Files(page).Single(copy => copy.File.Folder.EndsWith("Windows")), Files(page)[2]);
        Assert.Equal((false, false), (system.CanGo, linked.CanGo));
        Assert.StartsWith("Stays. The system needs it", system.Label);
        Assert.StartsWith("Stays. The same file has another name too", linked.Label);
        Assert.Contains("Not listed: 1 group where no file can be deleted to free space", page.Note);

        system.Mark = linked.Mark = true;
        page.KeepNewest();
        Assert.Equal(["not linked"], Files(page).Where(copy => copy.IsMarked).Select(copy => copy.File.Name));
        Assert.Equal((3000, 1000), (page.CanFree, page.MarkedSize));
    }

    [AvaloniaFact]
    public async Task What_is_in_the_recycle_bin_never_counts_as_the_copy_that_stays()
    {
        // the bin comes first, a folder of an older one last, and everything is just as old
        _disk.File(@"$Recycle.Bin\S-1-5-21\$R1.jpg", "one", size: 3000);
        _disk.File("Lake.jpg", "one", size: 3000);
        _disk.File("Cat.jpg", "two", size: 2000);
        _disk.File(@"RECYCLER\S-1-5-21\Dd1.jpg", "two", size: 2000);
        _disk.File(@"$Recycle.Bin\S-1-5-21\$R2.jpg", "three", size: 1000);
        _disk.File(@"Backup\Dog.jpg", "three", size: 1000);
        _disk.File("Dog.jpg", "three", size: 1000);
        var page = await SearchAsync();

        Assert.Equal(["Dog.jpg", "Dog.jpg"], Files(page).Select(copy => copy.File.Name));
        Assert.Equal("3 files not compared, in the Recycle Bin.", page.Note);
        page.KeepNewest();
        Assert.Equal((1, 1000), (page.MarkedCount, page.CanFree));

        var deleting = page.DeleteAsync();
        await AnswerAsync(yes: true);
        await deleting;
        Assert.Single(_disk.Log);
        Assert.Equal(["Cat.jpg", "Dog.jpg", "Lake.jpg"], _disk.Names.Where(name => name.EndsWith(".jpg") && !name.Contains(@"S-1-5-21")).Select(name => name.Split('\\')[^1]));

        await page.ShowNotCompared();
        var rows = Assert.IsType<IssuesPage>(_shell.Page).Rows;
        Assert.Equal(["$R1.jpg", "$R2.jpg", "Dd1.jpg"], rows.Select(row => row.Path.Split('\\')[^1]).Order(StringComparer.Ordinal));
        Assert.All(rows, row => Assert.Equal("Already in the Recycle Bin, so it doesn't count as a copy.", row.Reason));
    }

    [AvaloniaFact]
    public async Task Quick_choices_never_mark_or_rely_on_files_of_programs()
    {
        // the newest is a temporary one, the oldest belongs to a program
        _disk.File(@"Users\bob\AppData\Local\Temp\film.mp4", "film", modified: 400, size: 5000);
        _disk.File(@"Videos\film.mp4", "film", modified: 300, size: 5000);
        _disk.File(@"Backup\film.mp4", "film", modified: 200, size: 5000);
        _disk.File(@"Program Files\App\film.mp4", "film", modified: 100, size: 5000);
        // only one copy outside, and none at all
        _disk.File(@"Downloads\tool.dll", "tool", modified: 200, size: 3000);
        _disk.File(@"Program Files\App\tool.dll", "tool", modified: 300, size: 3000);
        _disk.File(@"Users\bob\AppData\Local\App\tool.dll", "tool", modified: 100, size: 3000);
        _disk.File(@"Program Files\App\logo.png", "logo", modified: 100, size: 2000);
        _disk.File(@"Program Files\Other\logo.png", "logo", modified: 200, size: 2000);
        // gone when Windows cleans up, and when the app is uninstalled
        _disk.File(@"Windows\Temp\setup.exe", "setup", modified: 300, size: 1500);
        _disk.File(@"Downloads\setup.exe", "setup", modified: 200, size: 1500);
        _disk.File(@"Backup\setup.exe", "setup", modified: 100, size: 1500);
        _disk.File(@"Android\media\com.example\photo.jpg", "photo", modified: 300, size: 1000);
        _disk.File(@"DCIM\photo.jpg", "photo", modified: 200, size: 1000);
        _disk.File(@"Backup\photo.jpg", "photo", modified: 100, size: 1000);
        var page = await SearchAsync();
        const string hint = "Apps can need their own copy of a file";
        Assert.Equal((hint, 14), (page.Hint, Files(page).Count(copy => copy.CanGo)));

        page.KeepNewest();
        Assert.Equal([@"Backup\film.mp4", @"Backup\setup.exe", @"Backup\photo.jpg"], Marked());
        // the one of Windows can't be marked anyway
        Assert.Equal($"{hint}. 7 copies in program folders were not marked.", page.Hint);
        page.KeepOldest();
        Assert.Equal([@"Videos\film.mp4", @"Downloads\setup.exe", @"DCIM\photo.jpg"], Marked());
        page.ClearMarks();
        Assert.Empty(Marked());
        Assert.Equal(hint, page.Hint);

        // by hand they are like any other copy
        Files(page).Single(copy => copy.File.Folder.EndsWith(@"Local\Temp")).Mark = true;
        Assert.Equal([@"Users\bob\AppData\Local\Temp\film.mp4"], Marked());

        string[] Marked() => Files(page).Where(copy => copy.IsMarked).Select(copy => _shell.Scan!.Tree.FullPath(copy.Index)[(FakeDisk.Root.Length + 1)..]).ToArray();
    }

    [AvaloniaFact]
    public async Task The_buttons_start_and_stop_the_search()
    {
        Copies("photo", 2, 1000);
        var page = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        using var gate = new ManualResetEventSlim();
        _afterComparing = () => gate.Wait(TimeSpan.FromSeconds(30));

        var stopped = Click("Find duplicates");
        Click(stopped.StopText);
        Assert.Equal((true, "Stopping"), (stopped.IsStopping, stopped.Text));
        gate.Set();
        await Wait.UntilAsync(() => _shell.Work is null);

        Click("Search again");
        await Wait.UntilAsync(() => _shell.Work is null);
        Assert.Equal((1, ""), (Groups(page).Length, page.Note));

        Work Click(string text)
        {
            screen.Capture();
            var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && (button.Content as string ?? AutomationProperties.GetName(button)) == text);
            var place = screen.PointIn(button);
            screen.Window.MouseDown(place, MouseButton.Left);
            screen.Window.MouseUp(place, MouseButton.Left);
            return _shell.Work!;
        }
    }

    [AvaloniaFact]
    public async Task Marks_can_not_change_while_the_question_is_prepared()
    {
        Copies("photo", 3, 1000);
        var page = await SearchAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        page.KeepNewest();
        page.Selected = Files(page)[2];
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        var controls = screen.Window.GetVisualDescendants()
            .Where(control => control is CheckBox { IsEffectivelyVisible: true } or Button { Content: "Keep newest" or "Keep oldest" or "Clear" }).Cast<Control>().ToArray();
        Assert.Equal(6, controls.Length);
        using var gate = new ManualResetEventSlim();
        _whileChecking = () => gate.Wait(TimeSpan.FromSeconds(30));

        var deleting = page.DeleteAsync();
        screen.Settle();
        Assert.StartsWith("Checking", _shell.Work!.Text);
        Assert.All(controls, control => Assert.False(control.IsEffectivelyEnabled));
        Files(page)[2].Mark = false;
        list.ContainerFromIndex(3)!.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        page.KeepOldest();
        page.ClearMarks();
        Assert.Equal([false, true, true], Files(page).Select(copy => copy.IsMarked));

        gate.Set();
        await AnswerAsync(yes: false);
        await deleting;
        screen.Settle();
        Assert.True(Files(page)[2].Mark);
        // the last copy keeps its lock
        Assert.Equal(5, controls.Count(control => control.IsEffectivelyEnabled));
        page.ClearMarks();
        Assert.Equal(0, page.MarkedCount);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Marks_are_free_again_after_a_stop_or_an_error(bool stop)
    {
        Copies("photo", 3, 1000);
        var page = await SearchAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        page.KeepNewest();
        screen.Capture();
        var keep = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Content is "Keep newest");
        using var gate = new ManualResetEventSlim();
        _whileChecking = () =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            throw new InvalidOperationException("No.");
        };

        var deleting = page.DeleteAsync();
        screen.Settle();
        Assert.False(keep.IsEffectivelyEnabled);
        if (stop)
            _shell.Work!.Stop();
        else
            gate.Set();
        await deleting;
        gate.Set();

        screen.Settle();
        Assert.Equal((stop, true), (_shell.Notice is null, keep.IsEffectivelyEnabled));
        Assert.Equal(2, page.MarkedCount);
        Files(page)[1].Mark = false;
        Assert.Equal(1, page.MarkedCount);
        page.KeepNewest();
        Assert.Equal(2, page.MarkedCount);
        Assert.Empty(_disk.Log);
    }

    [AvaloniaFact]
    public async Task Files_that_were_not_compared_are_counted_and_listed_with_the_reason()
    {
        Copies("fine", 2, 5000);
        foreach (var name in new[] { "locked", "changed", "closed" })
            Copies(name, 2, 1000 + name.Length);
        _disk.File("online", "online", EntryFlags.CloudOnly, size: 700);
        _disk.File("online too", "online", EntryFlags.CloudOnly | EntryFlags.Hidden, size: 700);
        _disk.File("empty and online", "", EntryFlags.CloudOnly);
        _disk.File("only for viewing", "fine", EntryFlags.ViewOnly, size: 5000);
        _disk.File(@".Trash-1\old", "fine", size: 5000);
        _disk.File("unknown", "", modified: 0);
        _disk.AfterOpen = name =>
        {
            if (name.StartsWith("locked 1"))
                throw new IOException("Locked.", unchecked((int)0x80070020));
            if (name.StartsWith("changed 1"))
                throw new IOException("The file changed since the scan.");
            if (name.StartsWith("closed 1"))
                throw new UnauthorizedAccessException("No.");
        };
        var page = await SearchAsync();

        Assert.Equal(["fine 1", "fine 2"], Files(page).Select(copy => copy.File.Name).Order());
        Assert.Equal((8, "8 files not compared, 2 of them only stored online, 1 view only and 1 in the Recycle Bin."), (page.NotCompared, page.Note.Split("duplicates. ")[^1]));
        await page.ShowNotCompared();
        var list = Assert.IsType<IssuesPage>(_shell.Page);
        Assert.Equal("8 files not compared", list.Title);
        Assert.Equal(
            [
                (@".Trash-1\old", "Already in the Recycle Bin, so it doesn't count as a copy."),
                ("changed 1", "The file changed since the scan."), ("closed 1", "Access denied"), ("locked 1", "In use by another program"),
                ("online", "Only stored online. Reading it would download it."), ("online too", "Only stored online. Reading it would download it."),
                ("only for viewing", "View only. This access can't delete it."),
                ("unknown", "Its size is unknown, so it can't be compared."),
            ],
            list.Rows.Select(row => (row.Path[(FakeDisk.Root.Length + 1)..], row.Reason)).Order());
        _shell.Back();
        Assert.Same(page, _shell.Page);
    }

    [AvaloniaFact]
    public async Task Only_marked_copies_are_deleted_after_the_question()
    {
        Copies("photo", 3, 1000);
        Copies("film", 2, 5000);
        var page = await SearchAsync();
        page.KeepNewest();
        var kept = Files(page).Where(copy => !copy.IsMarked).Select(copy => copy.File.Name).ToArray();
        Files(page).Single(copy => copy.File.Name == "photo 2").Mark = false;

        var deleting = page.DeleteAsync();
        await AnswerAsync(yes: false);
        await deleting;
        Assert.Empty(_disk.Log);
        Assert.Equal(2, page.MarkedCount);

        deleting = page.DeleteAsync();
        await AnswerAsync(yes: true);
        await deleting;
        Assert.Equal(["recycle film 1", "recycle photo 1"], _disk.Log.Order());
        Assert.Equal(["photo 3", "photo 2"], Files(page).Select(copy => copy.File.Name));
        Assert.Equal((0, 1000, 1), (page.MarkedCount, page.CanFree, Groups(page).Length));
        Assert.Contains("film 2", kept);

        Files(page)[1].Mark = true;
        deleting = page.DeleteAsync();
        await AnswerAsync(yes: true);
        await deleting;
        Assert.Equal((false, "No duplicates left", "Search again"), (page.HasRows, page.Headline, page.SearchText));
        Assert.Equal(["film 2", "photo 3"], _disk.Names.Where(name => name != ""));
    }

    [AvaloniaFact]
    public async Task A_copy_that_no_longer_has_a_twin_is_not_deleted()
    {
        Copies("photo", 2, 1000);
        var page = await SearchAsync();
        page.KeepNewest();
        // the one to keep changes after the search
        _disk.File("photo 2", "other", modified: 1001, size: 1000);

        var deleting = page.DeleteAsync();
        await AnswerAsync(yes: true);
        await deleting;
        Assert.Empty(_disk.Log);
        Assert.Contains("1 file couldn't be deleted", _shell.Notice!.Text);
        Assert.True(page.HasRows);
    }

    [AvaloniaFact]
    public async Task What_other_pages_delete_leaves_the_list_and_one_copy_loses_its_mark()
    {
        Copies("photo", 3, 1000);
        Copies("film", 2, 5000);
        var page = await SearchAsync();
        page.KeepNewest();
        var tree = _shell.Scan!.Tree;

        // the only copies without a mark
        tree.Remove(FakeDisk.Find(tree, "photo 3"));
        tree.Remove(FakeDisk.Find(tree, "film 2"));
        _shell.Scan.ReportChange();

        Assert.Equal([("photo 2", false), ("photo 1", true)], Files(page).Select(copy => (copy.File.Name, copy.IsMarked)));
        Assert.Equal((1, 1000, 1000), (page.MarkedCount, page.MarkedSize, page.CanFree));
    }

    [AvaloniaTheory]
    [InlineData(@"Windows\photo")]
    [InlineData(@"Program Files\photo")]
    public async Task A_copy_of_the_system_or_a_program_never_replaces_the_one_that_was_kept(string other)
    {
        Copies("photo", 2, 1000);
        _disk.File(other, "photo", modified: 5000, size: 1000);
        var page = await SearchAsync();
        page.KeepNewest();
        Assert.Equal(["photo 1"], Files(page).Where(copy => copy.IsMarked).Select(copy => copy.File.Name));

        _shell.Scan!.Tree.Remove(FakeDisk.Find(_shell.Scan.Tree, "photo 2"));
        _shell.Scan.ReportChange();

        Assert.Equal((2, 0), (Files(page).Length, page.MarkedCount));
    }

    [AvaloniaFact]
    public async Task Cancel_reacts_at_once_and_keeps_what_was_found()
    {
        for (var i = 1; i <= 20; i++)
            Copies($"photo {i}", 2, 1000 + i);
        var page = await ScanAsync();
        await Timing.WithinASecondAsync(async () =>
        {
            using var gate = new ManualResetEventSlim();
            var opened = 0;
            _disk.AfterOpen = _ =>
            {
                // the first ones are read, all others hang like on a drive that is gone
                if (Interlocked.Increment(ref opened) > 20)
                    gate.Wait(TimeSpan.FromSeconds(30));
            };
            var searching = page.SearchAsync();
            await Wait.UntilAsync(() => page.ProgressText == "20 of 40 files");
            Assert.Equal((true, false, "Step 2 of 3"), (page.IsSearching, page.CanSearch, page.Explanation));
            Assert.Equal((page.Headline, 0.5), (_shell.Work!.Text, page.ProgressShare));
            Assert.True(page.BytesRead > 0);

            var clock = Stopwatch.StartNew();
            _shell.Work.Stop();
            Assert.Equal("Stopping", _shell.Work.Text);
            await searching;
            gate.Set();
            return clock.ElapsedMilliseconds;
        });
        Assert.InRange(Groups(page).Length, 8, 10);
        Assert.StartsWith("At least ", page.Summary);
        Assert.StartsWith("The search was stopped, so there can be more duplicates.", page.Note);
        Assert.Equal((false, true, true), (page.IsSearching, page.CanSearch, _shell.IsFree));

        _disk.AfterOpen = null;
        await page.SearchAsync();
        Assert.Equal((20, ""), (Groups(page).Length, page.Note));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stop_while_the_list_is_made_ready_leaves_out_the_smallest(bool isLate)
    {
        for (var i = 0; i < 6000; i++)
            Copies($@"{i / 100}\{i}", 2, 1000 + i);
        var page = await ScanAsync();
        _afterComparing = () =>
        {
            _shell.Work!.Stop();
            if (isLate)
                Thread.Sleep(700);
        };

        await page.SearchAsync();

        var groups = Groups(page);
        Assert.Equal(6999, groups[0].Source.Size);
        // without a delay the time is enough for all, unless the PC is very busy, and then it says so
        Assert.Equal(groups.Length < 6000, page.Note.StartsWith("The search was stopped, so there can be more duplicates."));
        if (isLate)
            Assert.Equal((5000, 2000), (groups.Length, groups[^1].Source.Size));
    }

    /// <summary>A stop waits for the first group, so that one may not take a second when it has hundreds of thousands of files.</summary>
    [AvaloniaFact]
    public async Task One_huge_group_is_ready_as_quickly_as_many_small_ones()
    {
        const int count = 200_000;
        var clock = new Stopwatch();
        await Timing.CheckAsync(async () =>
        {
            var (many, one) = (await TimeAsync(500), await TimeAsync(count));
            return (one < many * 2, $"{one:0} ms, in small groups {many:0} ms");
        });

        async Task<double> TimeAsync(int inGroup)
        {
            for (var i = 0; i < count; i++)
                _disk.File($@"copies\{i}", size: 1000 + i / inGroup);
            _afterComparing = null;
            var page = await ScanAsync();
            _afterComparing = clock.Restart;
            await page.SearchAsync();
            var time = clock.Elapsed.TotalMilliseconds;
            Assert.Equal((count / inGroup, count), (Groups(page).Length, Files(page).Length));
            _disk.Lose("copies");
            return time;
        }
    }

    [AvaloniaFact]
    public async Task Says_why_nothing_is_listed()
    {
        _disk.File("alone", "alone");
        var page = await ScanAsync();
        Assert.Equal(("Find files with the same content", "Find duplicates", ""), (page.Headline, page.SearchText, page.Note));
        await page.SearchAsync();
        Assert.Equal(("No duplicates found", "No two of the files that were compared have the same content.", ""), (page.Headline, page.Explanation, page.Note));

        // a folder that couldn't be read
        _disk.Folder("closed");
        _disk.BeforeRead = name => _ = name == "closed" ? throw new UnauthorizedAccessException("No.") : 0;
        page = await SearchAsync();
        Assert.Equal(("No duplicates found", "The scan couldn't read everything, so there can be more duplicates."), (page.Headline, page.Note));

        _disk.BeforeRead = null;
        Copies(@"Windows\system", 2, 1000);
        page = await SearchAsync();
        Assert.Equal("No copy that can be deleted", page.Headline);
        Assert.StartsWith("Not listed: 1 group", page.Note);
    }

    [AvaloniaFact]
    public async Task A_scan_from_another_device_can_not_be_searched()
    {
        var tree = new FileTree("/storage/emulated/0");
        tree.AddChildren(FileTree.Root, [new("a", 5, 5, 1, 0), new("b", 5, 5, 1, 0)]);
        tree.Complete();
        _shell.Use(SamplePlatform.Scan(tree));
        var page = Assert.IsType<DuplicatesPage>(_shell.Tabs[4].Page);
        Assert.False(page.CanSearch);
        Assert.Contains("another device", page.Explanation);
        await page.SearchAsync();
        Assert.Null(_shell.Notice);
        Assert.False(page.IsSearching);
    }

    [AvaloniaFact]
    public async Task An_error_is_said_and_the_search_can_start_again()
    {
        Copies("photo", 2, 1000);
        var page = await SearchAsync();
        Assert.True(page.HasRows);
        // read by the page, after the search
        _sample.Failure = new InvalidOperationException("Out of memory.");
        using var broken = new SamplePlatform();
        var shell = new Shell(Fake.Of<IPlatform>((name, arguments) => name switch
        {
            "CreateLister" => throw new InvalidOperationException("Out of memory."),
            _ => typeof(IPlatform).GetMethod(name)!.Invoke(broken, arguments),
        }));
        shell.Use(SamplePlatform.Scan(_shell.Scan!.Tree));
        page = (DuplicatesPage)shell.Tabs[4].Page;
        await page.SearchAsync();
        Assert.Equal("The search for duplicates didn't work. Out of memory.", shell.Notice!.Text);
        Assert.Equal((false, true, "Find duplicates"), (page.IsSearching, page.CanSearch, page.SearchText));
    }

    [AvaloniaFact]
    public async Task Marks_and_opens_with_keyboard_and_pointer()
    {
        Copies("photo", 3, 1000);
        Copies("film", 2, 5000);
        var page = await SearchAsync();
        using var screen = new Screen(new MainView(_shell), 1280, 820);
        screen.Capture();
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(7, page.Rows.Count);

        // the arrow keys only stop at files
        list.ContainerFromIndex(1)!.Focus();
        Press(PhysicalKey.Space);
        Assert.Equal((1, "film 2"), (page.MarkedCount, page.Selected!.File.Name));
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.Space);
        Assert.Equal(1, page.MarkedCount);
        Press(PhysicalKey.ArrowDown);
        Assert.Equal("photo 3", page.Selected!.File.Name);

        // twice on a box is two changes, and never opens another page
        var box = list.ContainerFromIndex(5)!.GetVisualDescendants().OfType<CheckBox>().Single();
        Click(box);
        Assert.Equal((2, true), (page.MarkedCount, box.IsChecked));
        Click(box);
        Assert.Equal((1, false), (page.MarkedCount, box.IsChecked));
        Assert.Same(page, _shell.Page);

        Press(PhysicalKey.Delete);
        await AnswerAsync(yes: false);
        await Wait.UntilAsync(() => _shell.IsFree);
        screen.Settle();
        list.ContainerFromIndex(5)!.Focus();
        Press(PhysicalKey.Enter);
        Assert.IsType<FoldersPage>(_shell.Page);
        Assert.Equal("photo 2", _shell.Scan!.Tree.Name(_shell.Scan.Selected!.Value));

        // marks are still there after a visit to another page
        _shell.Show(page);
        screen.Settle();
        Assert.Equal(1, page.MarkedCount);

        void Press(PhysicalKey key)
        {
            screen.Window.KeyPressQwerty(key, RawInputModifiers.None);
            screen.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            screen.Settle();
        }

        void Click(Visual target)
        {
            var place = screen.PointIn(target);
            screen.Window.MouseDown(place, MouseButton.Left);
            screen.Window.MouseUp(place, MouseButton.Left);
            screen.Settle();
        }
    }

    [AvaloniaTheory]
    [InlineData(360, 640)]
    [InlineData(800, 360)]
    [InlineData(900, 600)]
    public async Task Focus_is_never_behind_the_floating_bar(int width, int height)
    {
        for (var i = 0; i < 10; i++)
            Copies($"photo {i}", 3, 1000 + i);
        var page = await SearchAsync();
        page.KeepNewest();
        using var screen = new Screen(new MainView(_shell), width, height);
        screen.Capture();
        var results = screen.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Results");
        var seen = new HashSet<Control>();
        var rows = new HashSet<object?>();
        while (Focused() is not ListBoxItem)
            Press(Key.Tab);
        for (var i = 0; i < 25; i++)
            Press(Key.Down);
        for (var i = 0; i < 25; i++)
            Press(Key.Up);
        for (var i = 0; i < 30; i++)
            Press(Key.Tab, i < 15 ? RawInputModifiers.None : RawInputModifiers.Shift);

        Assert.True(rows.Count > 20, $"{rows.Count} rows");
        Assert.Contains(seen, control => control is Button { Content: "Keep oldest" });
        Assert.Contains(seen, control => control is Button { Command: not null, Content: StackPanel });

        Control? Focused() => screen.Window.FocusManager.GetFocusedElement() as Control;

        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            screen.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            screen.Settle();
            if (Focused() is not { } focused || !results.IsVisualAncestorOf(focused))
                return;
            screen.CheckIsClear(focused);
            seen.Add(focused);
            rows.Add((focused as ListBoxItem)?.DataContext);
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, 820, false)]
    [InlineData(1280, 820, true)]
    [InlineData(360, 760, false)]
    [InlineData(360, 760, true)]
    [InlineData(360, 640, false)]
    [InlineData(915, 412, false)]
    [InlineData(900, 600, true)]
    public async Task Every_state_can_be_read(int width, int height, bool dark)
    {
        string[] folders = [@"Photos\Summer at the lake", @"Backup\2024\Photos", "Downloads", @"Desktop\To sort"];
        string[] names = ["Lake at dawn.raw", "Birthday film.mp4", "Holiday plan.pdf", "Band practice.flac", "Old laptop.zip", "Kitchen drawing.psd", "Street parade.mov"];
        for (var i = 0; i < names.Length; i++)
        {
            for (var copy = 0; copy < 2 + i % 3; copy++)
                _disk.File($@"{folders[(i + copy) % 4]}\{names[i]}", names[i], modified: Day(20 * i + 90 * copy), size: (7 * i % 9 + 1) * 3 * MB + 345_678);
        }

        _disk.File(@"Windows\Fonts\Street parade.mov", "Street parade.mov", EntryFlags.System, Day(3), size: 7 * 6 % 9 * 3 * MB + 3 * MB + 345_678);
        _disk.File(@"Users\Sam\AppData\Local\Player\Band practice.flac", "Band practice.flac", modified: Day(400), size: 7 * 3 % 9 * 3 * MB + 3 * MB + 345_678);
        for (var i = 0; i < 30; i++)
            _disk.File($@"Cloud files\Film {i}.mp4", "x", EntryFlags.CloudOnly, Day(i), size: 90 * MB);
        _disk.Folder("Closed");
        _disk.BeforeRead = name => _ = name == "Closed" ? throw new UnauthorizedAccessException("No.") : 0;
        using var gate = new ManualResetEventSlim();
        var opened = 0;
        _disk.AfterOpen = _ =>
        {
            if (Interlocked.Increment(ref opened) > 14)
                gate.Wait(TimeSpan.FromSeconds(30));
        };
        var page = await ScanAsync();
        var view = new MainView(_shell);
        using var screen = new Screen(view, width, height, dark);
        Capture("start");

        var searching = page.SearchAsync();
        await Wait.UntilAsync(() => page.ProgressText.StartsWith("14 of"));
        Capture("searching");
        gate.Set();
        await searching;
        Capture("found");
        page.KeepNewest();
        var list = view.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        list.SelectedIndex = 2;
        Capture("marked");
        Assert.EndsWith("1 copy in a program folder was not marked.", page.Hint);
        screen.CheckFits("bar", "filters");
        var delete = view.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Command is not null && button.Content is StackPanel);
        Assert.Equal(delete.DesiredSize.Width, delete.Bounds.Width, 1.0);
        // a group's title and at least one file
        Assert.True(list.Bounds.Height > 100, $"The list is only {list.Bounds.Height} high.");
        var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "Results");
        Assert.Equal(height < (width < 720 ? 600 : 740), scroll.Extent.Height > scroll.Viewport.Height);
        var deleting = page.DeleteAsync();
        await Wait.UntilAsync(() => _shell.Dialog is not null);
        Capture("question");
        await AnswerAsync(yes: false);
        await deleting;

        _disk.AfterOpen = null;
        foreach (var name in _disk.Names.Where(name => !name.Contains("Lake at dawn") && !name.StartsWith("Cloud")).ToArray())
            _disk.Lose(name);
        _disk.File("Lake at dawn.raw", "one");
        page = await SearchAsync();
        Capture("nothing");

        void Capture(string name)
        {
            name = $"duplicates-{name}-{width}x{height}{(dark ? "-dark" : "")}";
            Glass.SetLevel(view, GlassLevel.Blur);
            screen.Capture(name);
            screen.CheckNames(name);
            screen.CheckRings(name);
            screen.CheckText(name);
        }
    }

    private static uint Day(int before) => FileTree.ToSeconds(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc).AddDays(-before));

    private static CopyGroup[] Groups(DuplicatesPage page) => page.Rows.OfType<CopyGroup>().ToArray();

    private static CopyRow[] Files(DuplicatesPage page) => page.Rows.OfType<CopyRow>().ToArray();

    /// <summary>Identical files, the last one is the newest.</summary>
    private void Copies(string name, int count, long size)
    {
        for (var i = 1; i <= count; i++)
            _disk.File($"{name} {i}", name, modified: 1000 + (uint)i, size: size);
    }

    private async Task<DuplicatesPage> ScanAsync()
    {
        await _shell.Start.RefreshAsync();
        await _shell.ScanAsync(FakeDisk.Root, "Sample", AccessMode.Standard);
        var page = Assert.IsType<DuplicatesPage>(_shell.Tabs[4].Page);
        _shell.Show(page);
        return page;
    }

    private async Task<DuplicatesPage> SearchAsync()
    {
        var page = await ScanAsync();
        await page.SearchAsync();
        Assert.Null(_shell.Notice);
        return page;
    }

    private async Task AnswerAsync(bool yes)
    {
        await Wait.UntilAsync(() => _shell.Dialog is { Answer.IsCompleted: false, IsUnlocked: true });
        if (yes)
            _shell.Dialog!.Yes();
        else
            _shell.Dialog!.No();
    }
}
