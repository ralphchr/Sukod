using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Sukod.Core;

namespace Sukod.Tests;

public class ScannerTests
{
    private static NewEntry File(string name, long size, UInt128 id = default) =>
        new(name, size, size, 0, EntryFlags.None, id);

    private static NewEntry Folder(string name) => new(name, 0, 0, 0, EntryFlags.Folder);

    private static Task<ScanResult> Scan(
        string root, IFileLister lister, IProgress<ScanProgress>? progress = null, CancellationToken? cancel = null) =>
        Scanner.ScanAsync(new ScanRequest(root, AccessMode.Standard, lister), progress, cancel ?? TestContext.Current.CancellationToken);

    private static int Find(FileTree tree, string name) =>
        tree.Descendants(FileTree.Root).Single(i => tree.Name(i) == name);

    [Fact]
    public async Task Finds_every_file_with_exact_totals()
    {
        using var folder = new TestFolder();
        folder.File("plain.txt", 1);
        folder.File(".dotfile", 2);
        folder.File("hidden", 4, FileAttributes.Hidden);
        folder.File("system", 8, FileAttributes.System);
        folder.File("protected", 16, FileAttributes.Hidden | FileAttributes.System);
        folder.File("readonly", 32, FileAttributes.ReadOnly);
        folder.Folder("secret", FileAttributes.Hidden | FileAttributes.System);
        folder.File(@"secret\inside", 64, FileAttributes.Hidden);
        folder.File(@"a\b\c\deep", 128);
        folder.Folder("empty");

        var result = await Scan(folder.Path, new PortableLister());

        System.IO.File.SetAttributes(Path.Join(folder.Path, "readonly"), FileAttributes.Normal);
        var tree = result.Tree;
        Assert.True(result.IsComplete);
        Assert.Equal(255, tree.Size(FileTree.Root));
        Assert.Equal(8, tree.FileCount(FileTree.Root));
        Assert.Equal(5, tree.FolderCount(FileTree.Root));
        Assert.Equal(EntryFlags.None, tree.Flags(Find(tree, ".dotfile")));
        Assert.Equal(EntryFlags.Hidden, tree.Flags(Find(tree, "hidden")));
        Assert.Equal(EntryFlags.System, tree.Flags(Find(tree, "system")));
        const EntryFlags all = EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected;
        Assert.Equal(all, tree.Flags(Find(tree, "protected")));
        Assert.Equal(all | EntryFlags.Folder, tree.Flags(Find(tree, "secret")));
        Assert.InRange(tree.Modified(Find(tree, "deep"))!.Value, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
    }

    [Fact]
    public async Task Links_are_listed_but_not_followed()
    {
        using var folder = new TestFolder();
        folder.File(@"real\file", 10);
        folder.Junction("loop", folder.Path);
        folder.Junction(@"real\sibling", folder.Folder("other"));
        folder.File(@"other\file2", 5);

        var tree = (await Scan(folder.Path, new PortableLister())).Tree;

        Assert.Equal(15, tree.Size(FileTree.Root));
        Assert.Equal(2, tree.FileCount(FileTree.Root));
        Assert.Equal(EntryFlags.Folder | EntryFlags.Link, tree.Flags(Find(tree, "loop")));
        Assert.Equal((0, 0), tree.Children(Find(tree, "sibling")));
    }

    [Fact]
    public async Task Symbolic_links_are_not_followed()
    {
        using var folder = new TestFolder();
        var file = folder.File("file", 10);
        try
        {
            System.IO.File.CreateSymbolicLink(Path.Join(folder.Path, "to-file"), file);
            Directory.CreateSymbolicLink(Path.Join(folder.Path, "to-folder"), folder.Path);
        }
        catch (IOException)
        {
            Assert.Skip("Symbolic links need developer mode or administrator rights.");
        }

        var tree = (await Scan(folder.Path, new PortableLister())).Tree;

        Assert.Equal(10, tree.Size(FileTree.Root));
        Assert.Equal(EntryFlags.Link, tree.Flags(Find(tree, "to-file")));
        Assert.Equal(EntryFlags.Folder | EntryFlags.Link, tree.Flags(Find(tree, "to-folder")));
    }

    [Fact]
    public async Task Hard_links_are_counted_once()
    {
        var other = (UInt128)7 << 64;
        var lister = new FakeLister((path, entries, _, _) => entries.AddRange(path switch
        {
            @"X:\r" => [Folder("a"), Folder("b"), File("one", 100, 7), File("unknown", 1), File("unknown2", 1)],
            _ => [File("again", 100, 7), File("same half", 10, other + (path == @"X:\r\a" ? 1u : 2u)), File("zero half", 1000, other)],
        }));

        var tree = (await Scan(@"X:\r", lister)).Tree;

        Assert.Equal(100 + 1 + 1 + 10 + 10 + 1000, tree.Size(FileTree.Root));
        Assert.Equal(9, tree.FileCount(FileTree.Root));
        Assert.Equal(3, tree.Descendants(FileTree.Root).Count(i => tree.Has(i, EntryFlags.HardLinkCopy)));
    }

    [Fact]
    public async Task The_first_path_of_a_hard_link_counts_whatever_the_order()
    {
        const int folders = 40, files = 500;
        static string Name(int folder) => $"f{folder:00}";
        // few different ids, so most files have several names, spread over two volumes
        static UInt128 Id(int folder, int file) =>
            new((ulong)(folder % 2), (ulong)new Random(folder * files + file).Next(1, 8_000));

        var paths = Enumerable.Range(0, folders)
            .SelectMany(d => Enumerable.Range(0, files).Select(f => (Path: $@"X:\r\{Name(d)}\{f}", Id: Id(d, f))));
        var expected = paths.GroupBy(p => p.Id)
            .Select(g => (Path: g.Select(p => p.Path).Min(StringComparer.Ordinal)!, Linked: g.Count() > 1))
            .OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        Assert.Contains(expected, file => file.Linked);
        Assert.Contains(expected, file => !file.Linked);

        for (var run = 0; run < 5; run++)
        {
            var seed = run;
            var lister = new FakeLister((path, entries, _, _) =>
            {
                if (path == @"X:\r")
                {
                    var names = Enumerable.Range(0, folders).Select(d => Folder(Name(d))).ToArray();
                    new Random(seed).Shuffle(names);
                    entries.AddRange(names);
                    return;
                }

                Thread.Sleep(new Random(seed + path.GetHashCode()).Next(3));
                var folder = int.Parse(path[^2..]);
                entries.AddRange(Enumerable.Range(0, files).Select(f => File($"{f}", 1, Id(folder, f))));
            });

            var tree = (await Scan(@"X:\r", lister)).Tree;

            var counted = tree.Descendants(FileTree.Root)
                .Where(i => !tree.Has(i, EntryFlags.Folder | EntryFlags.HardLinkCopy))
                .Select(i => (tree.FullPath(i), tree.Has(i, EntryFlags.HardLinked))).OrderBy(file => file.Item1, StringComparer.Ordinal);
            Assert.Equal(expected, counted);
            Assert.Equal(expected.Length, tree.Size(FileTree.Root));
        }
    }

    [Fact]
    public async Task Hard_link_paths_are_compared_as_a_whole()
    {
        // names that start alike, with characters before and after the separator in the alphabet
        string[] names = ["a", "a b", "a!", "az", "a.a", "b", "~"];
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var kinds = new ConcurrentDictionary<string, NewEntry[]>();
            var lister = new FakeLister((path, entries, _, _) => entries.AddRange(kinds.GetOrAdd(path, _ =>
            {
                lock (random)
                    return [.. names.Where(_ => random.Next(2) == 0).Select(name =>
                        random.Next(path.Length < 12 ? 2 : 1) == 0 ? File(name, 1, 5) : Folder(name))];
            })));

            var tree = (await Scan(@"X:\", lister)).Tree;

            var files = tree.Descendants(FileTree.Root).Where(i => !tree.IsFolder(i)).ToArray();
            Assert.Equal(
                files.Select(tree.FullPath).Order(StringComparer.Ordinal).Take(1),
                files.Where(i => !tree.Has(i, EntryFlags.HardLinkCopy)).Select(tree.FullPath));
        }
    }

    public static TheoryData<Exception, IssueReason> Failures => new()
    {
        { new UnauthorizedAccessException("text"), IssueReason.AccessDenied },
        { new DirectoryNotFoundException("text"), IssueReason.Vanished },
        { new FileNotFoundException("text"), IssueReason.Vanished },
        { new IOException("text", unchecked((int)0x80070020)), IssueReason.InUse },
        { new IOException("text"), IssueReason.ReadError },
        { new InvalidOperationException("text"), IssueReason.ReadError },
        { new OperationCanceledException("text"), IssueReason.ReadError },
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task A_folder_that_fails_is_reported_and_keeps_what_was_read(Exception error, IssueReason reason)
    {
        var lister = new FakeLister((path, entries, _, _) =>
        {
            if (path == @"X:\r")
            {
                entries.AddRange([Folder("bad"), Folder("good")]);
                return;
            }

            entries.Add(File("before", 5));
            if (path == @"X:\r\bad")
                throw error;
        });

        var result = await Scan(@"X:\r", lister);

        Assert.Equal([new ScanIssue(@"X:\r\bad", reason, "text")], result.Issues);
        Assert.False(result.IsComplete);
        Assert.False(result.Cancelled);
        Assert.Equal(10, result.Tree.Size(FileTree.Root));
        Assert.True(result.Tree.Has(Find(result.Tree, "bad"), EntryFlags.Unreadable));
        Assert.False(result.Tree.Has(Find(result.Tree, "good"), EntryFlags.Unreadable));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_folder_the_lister_reports_itself_is_incomplete_too(bool alsoThrows)
    {
        var issue = new ScanIssue(@"X:\r\private", IssueReason.BlockedBySystem, "text");
        var entryIssue = new ScanIssue(@"X:\r\private\file", IssueReason.AccessDenied, "text");
        var lister = new FakeLister((path, entries, issues, _) =>
        {
            entries.Add(path == @"X:\r" ? Folder("private") : File("file", 5));
            if (path == @"X:\r")
                return;
            issues.AddRange([issue, entryIssue]);
            if (alsoThrows)
                throw new UnauthorizedAccessException();
        });

        var result = await Scan(@"X:\r", lister);

        Assert.Equal([issue, entryIssue], result.Issues);
        Assert.Equal(EntryFlags.Folder | EntryFlags.Unreadable, result.Tree.Flags(Find(result.Tree, "private")));
        Assert.Equal(5, result.Tree.Size(FileTree.Root));
    }

    [Fact]
    public async Task An_entry_that_is_already_unreadable_is_not_opened()
    {
        // the lister couldn't even tell whether this is a folder or a link
        var lister = new FakeLister((path, entries, issues, _) =>
        {
            Assert.Equal(@"X:\r", path);
            entries.Add(new("unclear", 0, 0, 0, EntryFlags.Folder | EntryFlags.Unreadable));
            issues.Add(new(@"X:\r\unclear", IssueReason.AccessDenied, "No details."));
        });

        var result = await Scan(@"X:\r", lister);

        Assert.Equal("No details.", Assert.Single(result.Issues).Detail);
        Assert.Equal(EntryFlags.Folder | EntryFlags.Unreadable, result.Tree.Flags(Find(result.Tree, "unclear")));
        Assert.False(result.Tree.Has(FileTree.Root, EntryFlags.Unreadable));
    }

    [Fact]
    public async Task A_denied_folder_is_reported()
    {
        using var folder = new TestFolder();
        folder.File("file", 3);
        var denied = new DirectoryInfo(folder.Folder("denied"));
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = denied.GetAccessControl();
        security.AddAccessRule(rule);
        denied.SetAccessControl(security);
        try
        {
            var result = await Scan(folder.Path, new PortableLister());

            var issue = Assert.Single(result.Issues);
            Assert.Equal((denied.FullName, IssueReason.AccessDenied), (issue.Path, issue.Reason));
            Assert.NotEmpty(issue.Detail);
            Assert.True(result.Tree.Has(Find(result.Tree, "denied"), EntryFlags.Unreadable));
            Assert.Equal(3, result.Tree.Size(FileTree.Root));
        }
        finally
        {
            security.RemoveAccessRule(rule);
            denied.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task An_unreadable_root_is_an_error()
    {
        using var folder = new TestFolder();
        var missing = Path.Join(folder.Path, "missing");

        var error = await Assert.ThrowsAsync<IOException>(() => Scan(missing, new PortableLister()));

        Assert.Contains(missing, error.Message);
        Assert.IsType<DirectoryNotFoundException>(error.InnerException);
    }

    [Theory]
    [InlineData("Windows")]
    [InlineData("C:Windows")]
    [InlineData("C:")]
    [InlineData("Volume{x}")]
    [InlineData("/Windows")]
    [InlineData(@"\Windows")]
    [InlineData(@"\\?\C:Windows")]
    public async Task A_root_that_depends_on_the_current_folder_is_refused(string root)
    {
        var read = false;
        var lister = new FakeLister((_, _, _, _) => read = true);

        var error = await Assert.ThrowsAsync<IOException>(() => Scan(root, lister));

        Assert.Contains(root, error.Message);
        Assert.False(read);
    }

    [Fact]
    public async Task Long_paths_and_odd_names_are_read()
    {
        using var folder = new TestFolder();
        var part = new string('x', 200);
        folder.File($@"{part}\{part}\{part}\far", 7);
        folder.File(@"ends with dot.\inside", 11);
        folder.File(@"ends with space \inside too", 13);
        folder.File("日本語 📁 é.txt", 17);
        folder.File("con", 19);
        folder.File("lone \uD800 half", 23);

        var result = await Scan(folder.Path, new PortableLister());

        Assert.Empty(result.Issues);
        Assert.Equal(7 + 11 + 13 + 17 + 19 + 23, result.Tree.Size(FileTree.Root));
        Assert.Equal(11, result.Tree.Size(Find(result.Tree, "ends with dot.")));
        Assert.Equal(17, result.Tree.Size(Find(result.Tree, "日本語 📁 é.txt")));
        Assert.Equal(23, result.Tree.Size(Find(result.Tree, "lone \uD800 half")));
        Assert.True(result.Tree.FullPath(Find(result.Tree, "far")).Length > 600);
    }

    [Fact]
    public async Task Very_deep_folders_are_scanned()
    {
        const int depth = 10_000;
        var lister = new FakeLister((path, entries, _, _) =>
            entries.Add(path.Length < depth * 2 + 2 ? Folder("d") : File("end", 9)));

        var tree = (await Scan(@"X:\", lister)).Tree;

        Assert.Equal(9, tree.Size(FileTree.Root));
        Assert.Equal(depth, tree.FolderCount(FileTree.Root));
    }

    [Fact]
    public Task Cancel_returns_within_a_second_and_late_workers_change_nothing() => Timing.WithinASecondAsync(async () =>
    {
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var late = new ConcurrentBag<string>();
        var stuck = new CountdownEvent(2);
        var lister = new FakeLister((path, entries, _, _) =>
        {
            if (path == @"X:\r")
            {
                entries.AddRange([Folder("stuck1"), Folder("stuck2"), File("early", 5)]);
                return;
            }

            // a system call that doesn't care about the cancel
            stuck.Signal();
            release.Wait(TestContext.Current.CancellationToken);
            entries.Add(File("late", 1000));
            late.Add(path);
            if (path == @"X:\r\stuck2")
                throw new IOException("late");
        });

        var scan = Scan(@"X:\r", lister, null, cancel.Token);
        Assert.True(stuck.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var time = await cancel.CancelAndTimeAsync(scan);
        var result = await scan;

        release.Set();
        Assert.True(SpinWait.SpinUntil(() => late.Count == 2, TimeSpan.FromSeconds(10)));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.True(result.Cancelled);
        Assert.False(result.IsComplete);
        Assert.Empty(result.Issues);
        Assert.Equal(4, result.Tree.Count);
        Assert.Equal(5, result.Tree.Size(FileTree.Root));
        // nobody should mistake these for empty folders
        Assert.True(result.Tree.Has(Find(result.Tree, "stuck1"), EntryFlags.Unreadable));
        return time;
    });

    [Fact]
    public async Task Cancel_keeps_what_was_found_and_marks_unreached_folders()
    {
        using var cancel = new CancellationTokenSource();
        var lister = new FakeLister((_, entries, _, token) =>
        {
            entries.AddRange([File("a", 5), Folder("never listed")]);
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
        });

        var result = await Scan(@"X:\r", lister, null, cancel.Token);

        Assert.True(result.Cancelled);
        Assert.Empty(result.Issues);
        Assert.Equal(5, result.Tree.Size(FileTree.Root));
        Assert.True(result.Tree.Has(Find(result.Tree, "never listed"), EntryFlags.Unreadable));
    }

    [Fact]
    public async Task What_is_left_out_on_purpose_does_not_count_as_unreadable()
    {
        var last = new List<ScanProgress>();
        var lister = new FakeLister((_, entries, issues, _) =>
        {
            entries.AddRange([File("a", 5), new("proc", 0, 0, 0, EntryFlags.Folder | EntryFlags.Link)]);
            issues.AddRange([new(@"X:\r\proc", IssueReason.LeftOut, "It takes no storage."), new(@"X:\r\a", IssueReason.ReadError, "No.")]);
        });

        var result = await Scan(@"X:\r", lister, new DirectProgress(last.Add));

        Assert.Equal((2, 1), (result.Issues.Count, last[^1].Issues));
    }

    [Fact]
    public async Task What_the_drive_uses_beyond_the_files_is_unaccounted()
    {
        var lister = new FakeLister((path, entries, _, _) => entries.AddRange(path == @"X:\"
            ? [Folder("d"), new("small", 100, 4096, 0, 0), new("sparse", 1_000_000, 8192, 0, 0), new("linked", 5000, 8192, 0, 0, 1)]
            : [new("hidden", 3000, 4096, 0, EntryFlags.Hidden), new("second name", 5000, 8192, 0, 0, 1)])) { ReportsSizeOnDisk = true };
        Task<ScanResult> On(DriveUsage? usage, IFileLister lister, bool stops = false) => Scanner.ScanAsync(
            new ScanRequest(@"X:\", AccessMode.Standard, lister, usage), null, new CancellationToken(stops));

        var scan = await On(new DriveUsage(Total: 100_000, Free: 60_000), lister);

        // the size on disk counts, and a file with two names counts once
        Assert.Equal(40_000 - 4096 - 8192 - 8192 - 4096, scan.Unaccounted);
        // what is deleted later was found by the scan
        scan.Tree.Remove(Find(scan.Tree, "small"));
        Assert.Equal(15_424, scan.Unaccounted);
        // files that were deleted during the scan
        Assert.Equal(-4576, (await On(new DriveUsage(100_000, 80_000), lister)).Unaccounted);
        // a guess would look like a fact
        Assert.Null((await On(null, lister)).Unaccounted);
        Assert.Null((await On(scan.Usage, lister, stops: true)).Unaccounted);
        Assert.Null((await On(scan.Usage, new FakeLister(lister.List))).Unaccounted);
    }

    [Fact]
    public async Task Progress_is_reported_by_time_and_ends_with_the_totals()
    {
        var reports = new List<ScanProgress>();
        using var hasFiles = new ManualResetEventSlim();
        var progress = new DirectProgress(report =>
        {
            reports.Add(report);
            if (report.Files > 0)
                hasFiles.Set();
        });
        var listed = 0;
        var lister = new FakeLister((path, entries, _, _) =>
        {
            if (path == @"X:\r")
            {
                entries.AddRange(Enumerable.Range(0, 200).Select(i => Folder($"f{i}")));
                return;
            }

            // the last folder ends after a report, also on a PC that is slow to send one
            if (Interlocked.Increment(ref listed) == 200)
                hasFiles.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Thread.Sleep(10);
            entries.AddRange(Enumerable.Range(0, 100).Select(i => File($"{i}", 1)));
        });

        var clock = Stopwatch.StartNew();
        await Scan(@"X:\r", lister, progress);

        // ten in a second and one at the end, not one for each folder
        Assert.InRange(reports.Count, 2, clock.ElapsedMilliseconds / 100 + 1);
        Assert.Contains(reports, report => report.Files is > 0 and < 20_000);
        var last = reports[^1];
        Assert.Equal((20_000, 200, 20_000, 0), (last.Files, last.Folders, last.Bytes, last.Issues));
        Assert.StartsWith(@"X:\r\f", last.CurrentFolder);
    }

    private sealed class DirectProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }
}
