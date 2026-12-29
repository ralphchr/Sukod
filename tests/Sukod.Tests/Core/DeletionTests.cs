using System.Diagnostics;
using Sukod.Core;

namespace Sukod.Tests;

public class DeletionTests
{
    private readonly FakeDisk _disk = new();

    private static int Find(FileTree tree, string name) => FakeDisk.Find(tree, name);

    private static string[] Names(FileTree tree, IEnumerable<int> indexes) =>
        indexes.Select(i => tree.FullPath(i)[(FakeDisk.Root.Length + 1)..]).Order(StringComparer.Ordinal).ToArray();

    private DeletionPlan Plan(FileTree tree, params string[] names) =>
        Deletion.Plan(tree, names.Select(name => Find(tree, name)), _disk);

    private Task<DeletionReport> Execute(
        FileTree tree, DeletionPlan plan, bool allowPermanent = false, IReadOnlyList<DuplicateGroup>? duplicates = null,
        CancellationToken? cancel = null) =>
        Deletion.ExecuteAsync(
            tree, plan, _disk, _disk, allowPermanent, duplicates, cancel ?? TestContext.Current.CancellationToken);

    /// <summary>Items that can't be recycled are deleted for good.</summary>
    private Task<DeletionReport> Delete(FileTree tree, params string[] names) => Execute(tree, Plan(tree, names), allowPermanent: true);

    [Fact]
    public async Task The_plan_counts_nothing_twice_and_lists_what_is_blocked()
    {
        _disk.File(@"a\one", "1");
        _disk.File(@"a\sub\two", "22", EntryFlags.Hidden);
        _disk.Folder(@"a\hidden", EntryFlags.Hidden);
        _disk.File(@"a\hidden\three", "333");
        _disk.File(@"b\locked", "4444", EntryFlags.ViewOnly);
        _disk.File(@"b\free", "55555", EntryFlags.System);
        _disk.File("usb", "666666");
        _disk.NotRecyclable.Add("usb");
        var tree = await _disk.Scan();

        var plan = Plan(tree, @"a\sub\two", "a", @"a\sub", "a", "b", @"b\free", "usb");

        // b itself is blocked, so its file is still deleted on its own
        Assert.Equal(["a", @"b\free", "usb"], Names(tree, plan.Items));
        Assert.Equal([new BlockedItem(Find(tree, "b"), DeletionBlock.ViewOnly)], plan.Blocked);
        Assert.Equal(["usb"], Names(tree, plan.PermanentItems));
        Assert.Equal((5, 17, 3), (plan.FileCount, plan.TotalSize, plan.HiddenOrSystemFiles));
        Assert.Empty(_disk.Log);
    }

    [Fact]
    public async Task Recycled_items_leave_the_tree_but_free_nothing_yet()
    {
        _disk.File(@"a\b\file", "12345");
        _disk.File("other", "123");
        _disk.File("stays", "1");
        var tree = await _disk.Scan();
        var (a, other) = (Find(tree, "a"), Find(tree, "other"));

        var report = await Execute(tree, Plan(tree, "a", "other"));

        Assert.Equal(["recycle a", "recycle other"], _disk.Log);
        Assert.Equal([a, other], report.Deleted);
        Assert.Equal((0, 80, false), (report.FreedSize, report.RecycledSize, report.Cancelled));
        Assert.Empty(report.Failed);
        Assert.Equal((1, 1), (tree.Size(FileTree.Root), tree.FileCount(FileTree.Root)));
    }

    [Fact]
    public async Task Items_that_cannot_be_recycled_need_permission()
    {
        _disk.File("usb");
        _disk.File("changed its mind");
        _disk.NotRecyclable.Add("usb");
        var tree = await _disk.Scan();
        var plan = Plan(tree, "usb", "changed its mind");

        Assert.Single((await Execute(tree, plan with { Items = plan.PermanentItems })).Failed);
        // the user was told that this one goes to the Recycle Bin
        _disk.NotRecyclable.Add("changed its mind");
        var report = await Execute(tree, plan, allowPermanent: true);

        Assert.Equal(["delete usb"], _disk.Log);
        Assert.Equal((10, 0), (report.FreedSize, report.RecycledSize));
        Assert.EndsWith("changed its mind", Assert.Single(report.Failed).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_mixed_selection_never_deletes_for_good_without_permission(bool allowPermanent)
    {
        _disk.File("file", "1");
        _disk.File(@"folder\inside", "22");
        _disk.File("usb file", "333");
        _disk.File(@"usb folder\inside", "4444");
        _disk.NotRecyclable.UnionWith(["usb file", "usb folder"]);
        var tree = await _disk.Scan();

        var plan = Plan(tree, "file", "folder", "usb file", "usb folder");
        var report = await Execute(tree, plan, allowPermanent);

        // these are what the second question is about
        Assert.Equal(["usb file", "usb folder"], Names(tree, plan.PermanentItems));
        Assert.Equal(4, plan.Items.Count);
        if (allowPermanent)
        {
            Assert.Equal(["recycle file", "recycle folder", "delete usb file", @"delete usb folder\inside", "delete usb folder"], _disk.Log);
            Assert.Equal((70, 30), (report.FreedSize, report.RecycledSize));
            Assert.Empty(report.Failed);
            return;
        }

        Assert.Equal(["recycle file", "recycle folder"], _disk.Log);
        Assert.Equal((0, 30), (report.FreedSize, report.RecycledSize));
        Assert.Equal([@"X:\data\usb file", @"X:\data\usb folder"], report.Failed.Select(issue => issue.Path));
    }

    [Fact]
    public async Task The_plan_counts_files_that_are_stored_online()
    {
        _disk.File("online", "1", EntryFlags.CloudOnly);
        _disk.File(@"a\online", "22", EntryFlags.CloudOnly);
        _disk.File(@"a\here", "333");
        _disk.File(@"a\gone", "4444", EntryFlags.CloudOnly);
        _disk.Folder(@"a\folder", EntryFlags.CloudOnly);
        _disk.File("not picked", "55555", EntryFlags.CloudOnly);
        var tree = await _disk.Scan();
        tree.Remove(Find(tree, @"a\gone"));

        var plan = Plan(tree, "online", "a", @"a\online");

        Assert.Equal((2, 3), (plan.CloudOnlyFiles, plan.CloudOnlySize));
        Assert.Empty(plan.Blocked);
    }

    public static TheoryData<string, IssueReason> Changes => new()
    {
        { "size", IssueReason.ReadError },
        { "date", IssueReason.ReadError },
        { "kind", IssueReason.ReadError },
        { "link", IssueReason.ReadError },
        { "gone", IssueReason.Vanished },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Changed_items_are_not_deleted(string change, IssueReason reason)
    {
        foreach (var (name, permanent) in new[] { ("file", false), ("file", true), (@"a\b\file", false), (@"a\b\file", true) })
        {
            var disk = new FakeDisk();
            disk.File(name, "123");
            var item = name.Split('\\')[0];
            if (permanent)
                disk.NotRecyclable.Add(item);
            var tree = await disk.Scan();
            var plan = Deletion.Plan(tree, [Find(tree, item)], disk);

            switch (change)
            {
                case "size":
                    disk.File(name, "1234");
                    break;
                case "date":
                    disk.File(name, "123", modified: 1001);
                    break;
                case "kind":
                    disk.Folder(name);
                    break;
                case "link":
                    disk.File(name, "123", EntryFlags.Link);
                    break;
                default:
                    disk.Lose(name);
                    break;
            }

            var before = disk.Names;
            var report = await Deletion.ExecuteAsync(tree, plan, disk, disk, true, null, TestContext.Current.CancellationToken);

            Assert.Equal(before, disk.Names);
            Assert.Empty(report.Deleted);
            Assert.Equal(reason, Assert.Single(report.Failed).Reason);
            Assert.False(tree.Has(Find(tree, name), EntryFlags.Removed));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_file_deep_inside_stops_a_folder_delete(bool permanent)
    {
        _disk.File(@"a\b\c\file");
        if (permanent)
            _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        var plan = Plan(tree, "a");
        _disk.File(@"a\b\c\new");

        var report = await Execute(tree, plan, allowPermanent: true);

        Assert.Empty(_disk.Log);
        Assert.Empty(report.Deleted);
        Assert.Contains("new", Assert.Single(report.Failed).Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_folder_can_go_after_something_in_it_was_deleted(bool permanent)
    {
        _disk.File(@"a\b\first");
        _disk.File(@"a\b\second");
        if (permanent)
            _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();

        await Delete(tree, @"a\b\first");
        // Windows gives a folder a new date when its content changes
        _disk.Folder(@"a\b", modified: 2000);
        var report = await Delete(tree, "a");

        Assert.Empty(report.Failed);
        Assert.Empty(_disk.Names);
        Assert.Equal(10, report.FreedSize + report.RecycledSize);

        // the same name again is a new file, not the one that was deleted
        var again = new FakeDisk();
        again.File(@"a\first");
        again.File(@"a\second");
        tree = await again.Scan();
        await Deletion.ExecuteAsync(
            tree, Deletion.Plan(tree, [Find(tree, @"a\first")], again), again, again, false, null, TestContext.Current.CancellationToken);
        again.File(@"a\first");
        report = await Deletion.ExecuteAsync(
            tree, Deletion.Plan(tree, [Find(tree, "a")], again), again, again, false, null, TestContext.Current.CancellationToken);
        Assert.Single(report.Failed);
        Assert.Contains(@"a\first", again.Names);
    }

    [Fact]
    public async Task Permanent_folder_deletes_go_bottom_up_and_leave_links_and_unknown_files_alone()
    {
        _disk.File(@"a\one");
        _disk.File(@"a\b\two");
        _disk.File(@"a\b\three");
        _disk.File(@"a\c\four");
        _disk.Folder(@"a\junction", EntryFlags.Link);
        _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        // appears after the check, right before the first deletion
        _disk.BeforeDelete = _ =>
        {
            _disk.BeforeDelete = null;
            _disk.File(@"a\b\unseen");
        };

        var report = await Delete(tree, "a");

        Assert.Equal(["a", @"a\b", @"a\b\unseen"], _disk.Names);
        Assert.Contains(@"delete a\junction", _disk.Log);
        Assert.Equal([@"a\b\three", @"a\b\two", @"a\c", @"a\junction", @"a\one"], Names(tree, report.Deleted));
        Assert.Equal(@"X:\data\a\b", Assert.Single(report.Failed).Path);
        Assert.Equal((40, 0), (report.FreedSize, report.RecycledSize));
        Assert.Equal((0, 2), (tree.FileCount(FileTree.Root), tree.FolderCount(FileTree.Root)));
    }

    [Fact]
    public async Task A_file_that_changes_during_a_folder_delete_survives()
    {
        _disk.File(@"a\b\first");
        _disk.File(@"a\later");
        _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = name =>
        {
            if (name == @"a\b\first")
                _disk.File(@"a\later", "changed");
        };

        var report = await Delete(tree, "a");

        Assert.Equal(["a", @"a\later"], _disk.Names);
        Assert.Equal([@"a\b"], Names(tree, report.Deleted));
        Assert.Equal(@"X:\data\a\later", Assert.Single(report.Failed).Path);
    }

    [Fact]
    public async Task A_file_that_is_edited_while_its_neighbours_are_deleted_survives()
    {
        _disk.File(@"a\1");
        _disk.File(@"a\2");
        _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = name =>
        {
            if (name == @"a\1")
                _disk.File(@"a\2", "edited", modified: 2000);
        };

        var report = await Delete(tree, "a");

        Assert.Equal(["a", @"a\2"], _disk.Names);
        Assert.Equal(@"X:\data\a\2", Assert.Single(report.Failed).Path);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("date")]
    [InlineData("other file")]
    public async Task A_file_that_changes_right_before_its_delete_survives(string change)
    {
        _disk.File("file", "old", id: 1);
        _disk.NotRecyclable.Add("file");
        var tree = await _disk.Scan();
        // too late for any check of the engine, so the remover has to notice
        _disk.BeforeDelete = _ => _disk.File(
            "file", change == "content" ? "edited" : "new", modified: change == "date" ? 2000u : 1000u, id: change == "other file" ? 2u : 1u);

        var report = await Delete(tree, "file");

        Assert.Equal(["file"], _disk.Names);
        Assert.Empty(report.Deleted);
        Assert.Single(report.Failed);
    }

    [Fact]
    public async Task A_recycle_that_fails_halfway_reports_what_is_really_gone()
    {
        _disk.File(@"a\gone1", "1");
        _disk.File(@"a\b\gone2", "22");
        _disk.File(@"a\b\kept", "333");
        _disk.File(@"a\c\d\gone3", "4444");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = _ =>
        {
            _disk.Lose(@"a\gone1");
            _disk.Lose(@"a\b\gone2");
            _disk.Lose(@"a\c");
            throw new IOException("in use", unchecked((int)0x80070020));
        };

        var report = await Delete(tree, "a");

        Assert.Equal([@"a\b\gone2", @"a\c", @"a\gone1"], Names(tree, report.Deleted));
        Assert.Equal(
            [new ScanIssue(@"X:\data\a", IssueReason.InUse, "Parts of it are gone, but not in the Recycle Bin. in use")], report.Failed);
        Assert.Equal((70, 0), (report.FreedSize, report.RecycledSize));
        Assert.Equal(3, tree.Size(FileTree.Root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_stops_before_the_next_entry(bool insideFolder)
    {
        using var cancel = new CancellationTokenSource();
        var prefix = insideFolder ? @"a\" : "";
        _disk.File($"{prefix}1");
        _disk.File($"{prefix}2");
        _disk.File($"{prefix}3");
        if (insideFolder)
            _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = _ => cancel.Cancel();

        var report = await Execute(
            tree, insideFolder ? Plan(tree, "a") : Plan(tree, "1", "2", "3"), allowPermanent: true, cancel: cancel.Token);

        Assert.True(report.Cancelled);
        Assert.Single(_disk.Log);
        Assert.Equal([$"{prefix}1"], Names(tree, report.Deleted));
        Assert.Empty(report.Failed);
    }

    [Fact]
    public async Task A_cancel_at_any_moment_is_never_reported_as_a_failure()
    {
        for (var moment = 1; ; moment++)
        {
            using var cancel = new CancellationTokenSource();
            var disk = new FakeDisk();
            disk.File(@"a\copy", "same", id: 1);
            disk.File("kept", "same", id: 2);
            disk.NotRecyclable.Add("a");
            var tree = await disk.Scan();
            DuplicateGroup[] groups = [Group(tree, @"a\copy", "kept")];
            var plan = Deletion.Plan(tree, [Find(tree, "a")], disk, groups);
            var listed = 0;
            disk.BeforeRead = _ =>
            {
                if (++listed == moment)
                    cancel.Cancel();
            };

            var report = await Deletion.ExecuteAsync(tree, plan, disk, disk, allowPermanent: true, groups, cancel.Token);

            Assert.Empty(report.Failed);
            if (report.Deleted.Count > 0)
                break;
            Assert.True(report.Cancelled);
            Assert.Contains(@"a\copy", disk.Names);
        }
    }

    [Fact]
    public async Task A_kept_copy_that_cannot_be_checked_afterwards_is_reported()
    {
        _disk.File("copy", "same", id: 1);
        _disk.File(@"b\kept", "same", id: 2);
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "copy", @"b\kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "copy")], _disk, groups);
        _disk.BeforeDelete = _ => _disk.BeforeRead = name =>
        {
            if (name == "b")
                throw new IOException("The drive is gone.");
        };

        var report = await Execute(tree, plan, duplicates: groups);

        Assert.Equal(["copy"], Names(tree, report.Deleted));
        Assert.Equal(@"X:\data\b\kept", Assert.Single(report.Failed).Path);
    }

    [Fact]
    public async Task An_item_that_cannot_be_checked_after_an_error_is_not_reported_as_gone()
    {
        _disk.File(@"a\file");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = name =>
        {
            _disk.Lose(name);
            _disk.BeforeRead = _ => throw new UnauthorizedAccessException("No access.");
            throw new IOException("The drive had a problem.");
        };

        var report = await Execute(tree, Plan(tree, @"a\file"));

        Assert.Empty(report.Deleted);
        Assert.Equal("The drive had a problem.", Assert.Single(report.Failed).Detail);
        Assert.False(tree.Has(Find(tree, @"a\file"), EntryFlags.Removed));
    }

    [Theory]
    [InlineData("a")]
    [InlineData(@"a\file")]
    public async Task An_item_that_a_failed_recycle_deleted_is_not_reported_as_recycled(string item)
    {
        _disk.File(@"a\file", "123");
        var tree = await _disk.Scan();
        _disk.BeforeDelete = name =>
        {
            _disk.Lose(name);
            throw new IOException("It was too big.");
        };

        var report = await Execute(tree, Plan(tree, item));

        Assert.Equal([item], Names(tree, report.Deleted));
        Assert.Equal((30, 0), (report.FreedSize, report.RecycledSize));
        Assert.Equal(
            [new ScanIssue($@"X:\data\{item}", IssueReason.ReadError, "It is gone, but not in the Recycle Bin. It was too big.")],
            report.Failed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_files_does_not_list_their_folders(bool recycle)
    {
        _disk.File(@"large\copy", "same", id: 1);
        _disk.File(@"large\kept", "same", id: 2);
        if (!recycle)
            _disk.NotRecyclable.Add(@"large\copy");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, @"large\copy", @"large\kept")];
        var plan = Deletion.Plan(tree, [Find(tree, @"large\copy")], _disk, groups);
        _disk.Listed.Clear();

        var report = await Execute(tree, plan, allowPermanent: true, duplicates: groups);

        Assert.Single(report.Deleted);
        Assert.Empty(_disk.Listed);
    }

    [Fact]
    public async Task Protected_items_are_refused_even_when_a_plan_lists_them()
    {
        _disk.File(@"core\file");
        var tree = await _disk.Scan();
        var plan = Plan(tree, "core");
        _disk.ProtectedPaths = new([@"x:\DATA\core\"], []);

        var report = await Execute(tree, plan);

        Assert.Empty(_disk.Log);
        Assert.Equal(IssueReason.AccessDenied, Assert.Single(report.Failed).Reason);
    }

    [Theory]
    [InlineData("/storage/emulated/0")]
    [InlineData("//localhost/C$")]
    public async Task Paths_of_the_other_system_are_refused(string root)
    {
        // Windows would read these as C:\storage and as a network share
        var tree = new FileTree(root);
        var file = tree.AddChildren(FileTree.Root, [new NewEntry("file", 0, 0, 0, EntryFlags.None)]);
        tree.Complete();

        var report = await Execute(tree, new DeletionPlan([file], [], [], 1, 0, 0, 0, 0, 0, 0));

        Assert.Empty(_disk.Log);
        Assert.Single(report.Failed);
    }

    private static DuplicateGroup Group(FileTree tree, params string[] names) =>
        new(tree.Size(Find(tree, names[0])), [.. names.Select(name => Find(tree, name))]);

    [Fact]
    public async Task One_copy_of_every_duplicate_is_kept()
    {
        foreach (var name in new[] { "1", "2", @"a\3", @"a\4", @"b\5" })
            _disk.File(name, "same");
        var tree = await _disk.Scan();
        var group = Group(tree, "1", "2", @"a\3", @"a\4", @"b\5");
        DeletionPlan PlanFor(params string[] names) =>
            Deletion.Plan(tree, names.Select(name => Find(tree, name)), _disk, [group]);

        Assert.Empty(PlanFor("1", "2", "a").Blocked);
        // a single file is given up rather than a folder
        var all = PlanFor("a", "b", "1", "2");
        Assert.Equal([new BlockedItem(Find(tree, "1"), DeletionBlock.LastCopy)], all.Blocked);
        Assert.Equal(["2", "a", "b"], Names(tree, all.Items));

        // copies that are already gone don't count
        await Delete(tree, "1", "2", "b");
        Assert.Equal(DeletionBlock.LastCopy, Assert.Single(PlanFor("a").Blocked).Reason);
        Assert.Empty(PlanFor("a").Items);
    }

    [Theory]
    [InlineData(@"$Recycle.Bin\S-1-5-21\$R1", EntryFlags.None)]
    [InlineData(".trashed-1798000000-photo", EntryFlags.None)]
    [InlineData("zz", EntryFlags.ViewOnly)]
    public async Task A_copy_in_the_trash_or_only_for_viewing_is_never_the_one_that_stays(string other, EntryFlags flags)
    {
        _disk.File("photo", "same", id: 1);
        _disk.File(other, "same", flags, id: 2);
        var tree = await _disk.Scan();
        foreach (var group in new[] { Group(tree, "photo", other), Group(tree, other, "photo") })
        {
            var plan = Deletion.Plan(tree, [Find(tree, "photo")], _disk, [group]);
            Assert.Equal([new BlockedItem(Find(tree, "photo"), DeletionBlock.LastCopy)], plan.Blocked);
            Assert.Empty(plan.Items);

            // also when the plan was made without the groups
            var report = await Execute(tree, Plan(tree, "photo"), duplicates: [group]);
            Assert.Contains("No identical copy", Assert.Single(report.Failed).Detail);
            Assert.Empty(_disk.Log);
        }
    }

    [Theory]
    [InlineData("system")]
    [InlineData("program")]
    public async Task What_can_vanish_by_itself_only_counts_when_nothing_else_was_left(string other)
    {
        _disk.ProtectedPaths = new([$@"{FakeDisk.Root}\system"], []) { ProgramFolders = [$@"{FakeDisk.Root}\program"] };
        _disk.File("1", "same", id: 1);
        _disk.File("2", "same", id: 2);
        _disk.File($@"{other}\3", "same", id: 3);
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, $@"{other}\3", "1", "2")];
        _disk.File("2", "changed", id: 2);

        var report = await Execute(tree, Plan(tree, "1"), duplicates: groups);
        Assert.Equal(@"No identical copy of X:\data\1 would be left outside program and system folders.", Assert.Single(report.Failed).Detail);
        Assert.Empty(_disk.Log);

        // the user's own choice
        tree.Remove(Find(tree, "2"));
        Assert.Empty((await Execute(tree, Plan(tree, "1"), duplicates: groups)).Failed);
        Assert.Equal(["recycle 1"], _disk.Log);
    }

    [Fact]
    public async Task A_kept_copy_that_is_lost_on_the_way_is_not_replaced_by_one_of_a_program()
    {
        _disk.ProtectedPaths = new([], []) { ProgramFolders = [$@"{FakeDisk.Root}\program"] };
        foreach (var name in new[] { "a", "kept", "z", @"program\p" })
            _disk.File(name, "same");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "a", "kept", "z", @"program\p")];
        _disk.BeforeDelete = _ => _disk.Lose("kept");

        var report = await Execute(tree, Plan(tree, "a", "z"), duplicates: groups);

        Assert.Equal(["recycle a"], _disk.Log);
        Assert.Equal([@"X:\data\kept", @"X:\data\z"], report.Failed.Select(issue => issue.Path));
        Assert.EndsWith("would be left outside program and system folders.", report.Failed[1].Detail);
    }

    [Fact]
    public async Task One_copy_that_stays_is_enough_to_look_at()
    {
        for (var i = 1; i <= 50; i++)
            _disk.File($"{i}", "same", id: (UInt128)i);
        var tree = await _disk.Scan();
        var opened = new List<string>();
        _disk.AfterOpen = opened.Add;
        DuplicateGroup[] groups = [Group(tree, [.. Enumerable.Range(1, 50).Select(i => $"{i}")])];

        var report = await Execute(tree, Plan(tree, "3", "2", "1"), duplicates: groups);

        Assert.Empty(report.Failed);
        Assert.Equal(["1", "2", "3", "4"], opened.Order());
    }

    [Fact]
    public Task Copies_that_went_earlier_do_not_slow_down_a_deletion() => Timing.CheckAsync(async () =>
    {
        var (many, none) = (await TimeAsync(20_000), await TimeAsync(0));
        return (many < none * 5, $"{many:0} ms after 20,000 others, {none:0} ms without them");

        static async Task<double> TimeAsync(int earlier)
        {
            const int count = 1000;
            var disk = new FakeDisk();
            for (var i = 0; i <= count; i++)
                disk.File($"{i}");
            for (var i = 0; i < earlier; i++)
                disk.File($@"earlier\{i}");
            var tree = await disk.Scan();
            var files = tree.Descendants(FileTree.Root).Where(i => !tree.IsFolder(i)).ToArray();
            if (earlier > 0)
            {
                tree.Remove(Find(tree, "earlier"));
                disk.Lose("earlier");
            }

            var plan = Deletion.Plan(tree, files.Where(i => !tree.Has(i, EntryFlags.Removed)).Take(count), disk);
            var clock = Stopwatch.StartNew();
            var report = await Deletion.ExecuteAsync(
                tree, plan, disk, disk, allowPermanent: false, [new DuplicateGroup(1, files)], TestContext.Current.CancellationToken);
            clock.Stop();
            Assert.Equal((count, 0), (report.Deleted.Count, report.Failed.Count));
            return clock.Elapsed.TotalMilliseconds;
        }
    });

    [Fact]
    public async Task The_last_copy_that_stays_is_rather_not_one_of_a_program()
    {
        _disk.ProtectedPaths = new([], []) { ProgramFolders = [$@"{FakeDisk.Root}\program"] };
        _disk.File(@"program\1", "same");
        _disk.File("2", "same");
        var tree = await _disk.Scan();
        var all = new[] { Find(tree, @"program\1"), Find(tree, "2") };

        var plan = Deletion.Plan(tree, all, _disk, [new DuplicateGroup(4, all)]);

        Assert.Equal([new BlockedItem(all[1], DeletionBlock.LastCopy)], plan.Blocked);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("date")]
    [InlineData("gone")]
    [InlineData("none")]
    public async Task Duplicates_are_compared_again_before_one_is_deleted(string change)
    {
        _disk.File("copy", "same", id: 1);
        _disk.File("kept", "same", id: 2);
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "copy", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "copy")], _disk, groups);
        if (change == "content")
            _disk.File("kept", "diff", id: 2);
        else if (change == "date")
            _disk.File("kept", "same", modified: 5, id: 2);
        else if (change == "gone")
            _disk.Lose("kept");

        var report = await Execute(tree, plan, duplicates: groups);

        if (change == "none")
        {
            Assert.Equal(["kept"], _disk.Names);
            Assert.Empty(report.Failed);
            return;
        }

        Assert.Empty(_disk.Log);
        Assert.Contains("No identical copy", Assert.Single(report.Failed).Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_kept_copy_lost_after_the_comparison_is_not_reported_as_deleted(bool recycle)
    {
        _disk.File("copy", "same", id: 1);
        _disk.File("kept", "same", id: 2);
        if (!recycle)
            _disk.NotRecyclable.Add("copy");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "copy", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "copy")], _disk, groups);
        _disk.AfterOpen = name =>
        {
            if (name == "kept")
                _disk.Lose(name);
        };

        var report = await Execute(tree, plan, allowPermanent: true, duplicates: groups);

        Assert.Empty(_disk.Log);
        Assert.Empty(report.Deleted);
        Assert.Equal(@"X:\data\copy", Assert.Single(report.Failed).Path);
        Assert.False(tree.Has(Find(tree, "kept"), EntryFlags.Removed));
    }

    [Fact]
    public async Task A_kept_copy_that_changes_during_the_comparison_counts_no_more()
    {
        _disk.File("copy", "same", id: 1);
        _disk.File("kept", "same", id: 2);
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "copy", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "copy")], _disk, groups);
        _disk.AfterOpen = name =>
        {
            if (name == "kept")
                _disk.File("kept", "edited", modified: 2000, id: 2);
        };

        var report = await Execute(tree, plan, duplicates: groups);

        Assert.Empty(_disk.Log);
        Assert.Contains("kept", Assert.Single(report.Failed).Detail);
    }

    [Fact]
    public async Task A_kept_copy_that_changes_during_a_folder_delete_saves_its_duplicate()
    {
        _disk.File(@"a\1", "other");
        _disk.File(@"a\2", "same", id: 1);
        _disk.File("kept", "same", id: 2);
        _disk.NotRecyclable.Add("a");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, @"a\2", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "a")], _disk, groups);
        _disk.BeforeDelete = _ => _disk.File("kept", "edited", modified: 2000, id: 2);

        var report = await Execute(tree, plan, allowPermanent: true, duplicates: groups);

        Assert.Equal([@"delete a\1"], _disk.Log);
        Assert.Equal(@"X:\data\a\2", Assert.Single(report.Failed).Path);
    }

    [Fact]
    public async Task A_folder_with_a_duplicate_needs_a_copy_outside_too()
    {
        _disk.File(@"a\copy", "same", id: 1);
        _disk.File("kept", "same", id: 2);
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, @"a\copy", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "a")], _disk, groups);
        _disk.File("kept", "diff", id: 2);

        Assert.Single((await Execute(tree, plan, duplicates: groups)).Failed);
        _disk.File("kept", "same", id: 2);
        Assert.Empty((await Execute(tree, plan, duplicates: groups)).Failed);
        Assert.Equal(["kept"], _disk.Names);
    }

    [Fact]
    public async Task The_same_file_under_two_paths_is_not_a_duplicate()
    {
        // the scanner would mark these, so take the marks from a scan without ids
        _disk.File("path1", "same");
        _disk.File("path2", "same");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "path1", "path2")];
        var plan = Deletion.Plan(tree, [Find(tree, "path1")], _disk, groups);
        _disk.File("path1", "same", id: 7);
        _disk.File("path2", "same", id: 7);

        var report = await Execute(tree, plan, duplicates: groups);

        Assert.Empty(_disk.Log);
        Assert.Single(report.Failed);

        // a real copy next to it makes it safe
        _disk.File("path2", "same", id: 8);
        Assert.Empty((await Execute(tree, plan, duplicates: groups)).Failed);
    }

    [Fact]
    public async Task Without_file_ids_duplicates_go_one_by_one_until_a_kept_copy_disappears()
    {
        foreach (var name in new[] { "path1", "path2", "path3", "path4" })
            _disk.File(name, "same");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, "path1", "path2", "path3", "path4")];
        var plan = Deletion.Plan(tree, new[] { "path1", "path2", "path3" }.Select(name => Find(tree, name)), _disk, groups);
        // path2 and path4 are one file
        _disk.BeforeDelete = name =>
        {
            if (name == "path2")
                _disk.Lose("path4");
        };

        var report = await Execute(tree, plan, duplicates: groups);

        Assert.Equal(["path3"], _disk.Names);
        Assert.Equal(["path1", "path2", "path4"], Names(tree, report.Deleted));
        Assert.Equal([@"X:\data\path4", @"X:\data\path3"], report.Failed.Select(issue => issue.Path));
        Assert.Equal(4, tree.Size(FileTree.Root));
    }

    [Fact]
    public async Task Without_file_ids_a_folder_with_several_copies_stays()
    {
        _disk.File(@"a\1", "same");
        _disk.File(@"a\2", "same");
        _disk.File("kept", "same");
        var tree = await _disk.Scan();
        DuplicateGroup[] groups = [Group(tree, @"a\1", @"a\2", "kept")];
        var plan = Deletion.Plan(tree, [Find(tree, "a")], _disk, groups);

        Assert.Single((await Execute(tree, plan, duplicates: groups)).Failed);
        Assert.Empty(_disk.Log);

        _disk.File(@"a\1", "same", id: 1);
        _disk.File(@"a\2", "same", id: 2);
        _disk.File("kept", "same", id: 3);
        Assert.Empty((await Execute(tree, plan, duplicates: groups)).Failed);
    }

    [Fact]
    public async Task Hard_links_free_space_only_with_their_last_name()
    {
        _disk.File("a1", "123", id: 1);
        _disk.File("a2", "123", id: 1);
        _disk.File("b1", "123", id: 2);
        _disk.File("b2", "123", id: 2);
        _disk.File("c1", "12345", id: 3);
        _disk.File("c2", "12345", id: 3);
        foreach (var name in _disk.Names)
            _disk.NotRecyclable.Add(name);
        _disk.NotRecyclable.Remove("c1");
        var tree = await _disk.Scan();

        var report = await Delete(tree, "a1", "b1");
        Assert.Equal((0, 0), (report.FreedSize, report.RecycledSize));
        // a and b look alike, but once all their names are gone both are counted
        report = await Delete(tree, "a2", "b2");
        Assert.Equal((60, 0), (report.FreedSize, report.RecycledSize));
        // the name in the Recycle Bin keeps the content
        report = await Delete(tree, "c1", "c2");
        Assert.Equal((0, 50), (report.FreedSize, report.RecycledSize));
    }

    [Fact]
    public async Task Real_files_are_deleted_without_following_links()
    {
        using var folder = new TestFolder();
        using var outside = new TestFolder();
        outside.File("target", 5);
        folder.File(@"a\b\file.", 10);
        folder.File(@"a\hidden", 20, FileAttributes.Hidden);
        folder.Junction(@"a\b\junction", outside.Path);
        folder.File("stays", 1);
        var lister = new PortableLister();
        var tree = (await Scanner.ScanAsync(
            new ScanRequest(folder.Path, AccessMode.Standard, lister), null, TestContext.Current.CancellationToken)).Tree;
        var a = tree.Children(FileTree.Root).First;
        Assert.Equal("a", tree.Name(a));
        var platform = new DeleteOnlyIn(folder.Path);

        var plan = Deletion.Plan(tree, [a], platform);
        var report = await Deletion.ExecuteAsync(
            tree, plan, platform, lister, allowPermanent: true, null, TestContext.Current.CancellationToken);

        Assert.Empty(report.Failed);
        Assert.Equal([a], report.Deleted);
        Assert.Equal(30, report.FreedSize);
        Assert.Equal([Path.Join(folder.Path, "stays")], Directory.GetFileSystemEntries(folder.Path));
        Assert.True(File.Exists(Path.Join(outside.Path, "target")));
    }

    [Theory]
    [InlineData(new[] { "one" }, 0, 1, 50)]
    [InlineData(new[] { "one", "one again" }, 50, 0, 0)]
    [InlineData(new[] { "folder" }, 5, 1, 20)]
    [InlineData(new[] { "folder", "one" }, 5, 2, 70)]
    [InlineData(new[] { "folder", "two again" }, 25, 0, 0)]
    [InlineData(new[] { "folder", "one", "one again", "two again" }, 75, 0, 0)]
    [InlineData(new[] { "three", "three again" }, 0, 1, 30)]
    [InlineData(new[] { "three", "three again", "three once more" }, 30, 0, 0)]
    // the names of these two files can't be told apart, so what is not counted has to be said
    [InlineData(new[] { "four", "four again" }, 0, 2, 80)]
    [InlineData(new[] { "four", "four again", "five" }, 40, 1, 40)]
    [InlineData(new[] { "four", "four again", "five", "five again" }, 80, 0, 0)]
    public async Task The_question_promises_no_more_than_the_deletion_frees(string[] names, long size, int uncounted, long uncountedSize)
    {
        var disk = new FakeDisk();
        disk.NotRecyclable.UnionWith(names);
        disk.File("one", new string('1', 50), id: 1);
        disk.File("one again", new string('1', 50), id: 1);
        disk.File(@"folder\two", new string('2', 20), id: 2);
        disk.File(@"folder\plain", new string('3', 5), id: 3);
        disk.File("two again", new string('2', 20), id: 2);
        foreach (var name in new[] { "three", "three again", "three once more" })
            disk.File(name, new string('4', 30), id: 4);
        foreach (var name in new[] { "four", "four again" })
            disk.File(name, new string('5', 40), id: 5);
        foreach (var name in new[] { "five", "five again" })
            disk.File(name, new string('6', 40), id: 6);
        var tree = await disk.Scan();

        var plan = Deletion.Plan(tree, names.Select(name => FakeDisk.Find(tree, name)), disk);
        Assert.Equal((size, uncounted, uncountedSize), (plan.TotalSize, plan.FilesWithOtherNames, plan.SizeWithOtherNames));
        var report = await Deletion.ExecuteAsync(tree, plan, disk, disk, allowPermanent: true, null, TestContext.Current.CancellationToken);
        Assert.Empty(report.Failed);
        // this disk uses ten times the size
        Assert.Equal(size * 10, report.FreedSize);

        // the last name of a file whose other name went earlier
        if (names is ["one"])
        {
            var last = Deletion.Plan(tree, [FakeDisk.Find(tree, "one again")], disk);
            Assert.Equal((50, 0), (last.TotalSize, last.FilesWithOtherNames));
        }
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, 2, 60)]
    [InlineData(new[] { 2 }, 1, 60)]
    [InlineData(new[] { 3 }, 1, 70)]
    [InlineData(new[] { 1, 2, 3, 4 }, 4, 130)]
    public void Names_that_differ_in_an_older_saved_scan_are_never_counted(int[] names, int uncounted, long uncountedSize)
    {
        var tree = new FileTree(FakeDisk.Root);
        tree.AddChildren(FileTree.Root,
        [
            new NewEntry("grown", 0, 0, 1000, EntryFlags.HardLinked), new NewEntry("grown again", 60, 60, 2000, EntryFlags.HardLinkCopy),
            new NewEntry("shrunk", 70, 70, 3000, EntryFlags.HardLinked), new NewEntry("shrunk again", 0, 0, 4000, EntryFlags.HardLinkCopy),
        ]);
        tree.Complete();

        var plan = Deletion.Plan(tree, names, new FakeDisk());

        Assert.Equal((0, uncounted, uncountedSize), (plan.TotalSize, plan.FilesWithOtherNames, plan.SizeWithOtherNames));
    }

    /// <summary>
    /// A generated folder with a\sub\file and b\file, and another folder outside with the same file. All look alike.
    /// </summary>
    private static async Task WithRealFiles(Func<TestFolder, TestFolder, FileTree, IPlatform, Task> test)
    {
        using var folder = new TestFolder();
        using var outside = new TestFolder();
        foreach (var file in new[] { folder.File(@"a\sub\file", 10), folder.File(@"b\file", 10), outside.File("file", 10) })
            File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var tree = (await Scanner.ScanAsync(
            new ScanRequest(folder.Path, AccessMode.Standard, new PortableLister()), null, TestContext.Current.CancellationToken)).Tree;

        await test(folder, outside, tree, new DeleteOnlyIn(folder.Path));

        Assert.True(File.Exists(Path.Join(outside.Path, "file")));
    }

    private static int Find(TestFolder folder, FileTree tree, string name) =>
        Enumerable.Range(1, tree.Count - 1).Single(i => tree.FullPath(i) == Path.Join(folder.Path, name));

    private static void ReplaceByLink(TestFolder folder, string name, string target)
    {
        Directory.Move(Path.Join(folder.Path, name), Path.Join(folder.Path, "moved"));
        folder.Junction(name, target);
    }

    private static Task<DeletionReport> Execute(
        FileTree tree, DeletionPlan plan, IPlatform platform, IFileLister lister, params DuplicateGroup[] groups) =>
        Deletion.ExecuteAsync(
            tree, plan, platform, lister, allowPermanent: true, groups, TestContext.Current.CancellationToken);

    [Fact]
    public Task A_kept_copy_whose_folder_became_a_link_to_the_duplicate_is_no_copy() =>
        WithRealFiles(async (folder, _, tree, platform) =>
        {
            var (item, kept) = (Find(folder, tree, @"a\sub\file"), Find(folder, tree, @"b\file"));
            var group = new DuplicateGroup(10, [item, kept]);
            var plan = Deletion.Plan(tree, [item], platform, [group]);
            ReplaceByLink(folder, "b", Path.Join(folder.Path, @"a\sub"));

            var report = await Execute(tree, plan, platform, new PortableLister(), group);

            Assert.Single(report.Failed);
            Assert.True(File.Exists(Path.Join(folder.Path, @"a\sub\file")));
        });

    [Fact]
    public Task A_folder_that_becomes_a_link_during_the_comparison_is_not_entered() =>
        WithRealFiles(async (folder, outside, tree, platform) =>
        {
            var (item, kept) = (Find(folder, tree, @"a\sub\file"), Find(folder, tree, @"b\file"));
            var group = new DuplicateGroup(10, [item, kept]);
            var plan = Deletion.Plan(tree, [item], platform, [group]);
            var real = new PortableLister();
            var swapped = false;
            var lister = new FakeLister(real.List)
            {
                Open = path =>
                {
                    if (!swapped && path.EndsWith(@"b\file"))
                    {
                        swapped = true;
                        ReplaceByLink(folder, @"a\sub", outside.Path);
                    }

                    return real.OpenRead(path);
                },
            };

            Assert.Single((await Execute(tree, plan, platform, lister, group)).Failed);
            Assert.True(swapped);
        });

    [Fact]
    public Task A_nested_folder_that_becomes_a_link_is_not_entered() =>
        WithRealFiles(async (folder, outside, tree, platform) =>
        {
            var plan = Deletion.Plan(tree, [Find(folder, tree, "a")], platform);
            var real = new PortableLister();
            var swapped = false;
            var lister = new FakeLister((path, entries, issues, cancel) =>
            {
                if (!swapped && path.EndsWith(@"a\sub"))
                {
                    swapped = true;
                    ReplaceByLink(folder, @"a\sub", outside.Path);
                }

                real.List(path, entries, issues, cancel);
            });

            Assert.Single((await Execute(tree, plan, platform, lister)).Failed);
            Assert.True(swapped);
        });

    [Fact]
    public async Task A_folder_that_became_a_link_is_not_entered()
    {
        using var folder = new TestFolder();
        using var outside = new TestFolder();
        var date = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(folder.File(@"a\file", 10), date);
        File.SetLastWriteTimeUtc(outside.File("file", 10), date);
        var lister = new PortableLister();
        var tree = (await Scanner.ScanAsync(
            new ScanRequest(folder.Path, AccessMode.Standard, lister), null, TestContext.Current.CancellationToken)).Tree;
        var file = tree.Children(tree.Children(FileTree.Root).First).First;
        var platform = new DeleteOnlyIn(folder.Path);
        var plan = Deletion.Plan(tree, [file], platform);
        Directory.Move(Path.Join(folder.Path, "a"), Path.Join(folder.Path, "moved"));
        folder.Junction("a", outside.Path);

        var report = await Deletion.ExecuteAsync(
            tree, plan, platform, lister, allowPermanent: true, null, TestContext.Current.CancellationToken);

        Assert.Contains("link", Assert.Single(report.Failed).Detail);
        Assert.True(File.Exists(Path.Join(outside.Path, "file")));
    }
}
