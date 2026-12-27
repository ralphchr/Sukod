using System.Collections.Concurrent;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>Names of one file that are listed with different details, as Windows does after a change through one of them.</summary>
public class DisagreeingNamesTests
{
    private const string Root = @"X:\r";

    /// <summary>Lists what a test wants, and gives other answers when one name is read alone.</summary>
    private sealed class OldListing(Func<string, NewEntry[]> list, Func<string, string, CancellationToken, NewEntry?> read) : IFileLister
    {
        public ConcurrentQueue<string> ReadAlone { get; } = [];

        public bool ReportsSizeOnDisk => true;

        public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel) =>
            entries.AddRange(list(folder));

        public NewEntry? Read(string folder, string name, CancellationToken cancel)
        {
            ReadAlone.Enqueue($@"{folder}\{name}");
            return read(folder, name, cancel);
        }

        public Stream OpenRead(string path) => throw new NotSupportedException();
    }

    private sealed class LastProgress : IProgress<ScanProgress>
    {
        public ScanProgress? Value { get; private set; }

        public void Report(ScanProgress value) => Value = value;
    }

    private static NewEntry File(string name, long size, uint modified, UInt128 id, EntryFlags flags = 0) =>
        new(name, size, size * 10, modified, flags, id);

    private static Task<ScanResult> Scan(OldListing lister, IProgress<ScanProgress>? progress = null, CancellationToken? cancel = null) =>
        Scanner.ScanAsync(new ScanRequest(Root, AccessMode.Standard, lister), progress, cancel ?? TestContext.Current.CancellationToken);

    [Fact]
    public async Task Totals_come_from_the_files_whatever_was_listed_first()
    {
        const int folders = 30, files = 400;
        // names of the same file, in different folders, are the ones with the same number
        static NewEntry Real(int file) => File($"{file}", 1000 + file, (uint)(5000 + file), (UInt128)file + 1);
        static bool Exists(int folder, int file) => new Random(folder * files + file).Next(8) == 0;
        static NewEntry Listed(int folder, int file) => new Random(file * folders + folder).Next(12) switch
        {
            0 => Real(file) with { Size = 0 },
            1 => Real(file) with { Size = 9_000_000 },
            2 => Real(file) with { Allocated = 1 },
            3 => Real(file) with { Modified = 7 },
            _ => Real(file),
        };
        var names = Enumerable.Range(0, files).Select(file => Enumerable.Range(0, folders).Where(folder => Exists(folder, file)).ToArray()).ToArray();
        var expected = names.Select((inside, file) => (File: file, Folders: inside, Listed: inside.Select(folder => Listed(folder, file)).Distinct().ToArray()))
            .Where(file => file.Folders.Length > 0).ToArray();
        var unsure = expected.Where(file => file.Listed.Length > 1).ToArray();
        Assert.InRange(unsure.Length, 50, files - 50);
        // names that agree are believed, because nothing tells that they are old
        var size = expected.Sum(file => file.Listed.Length > 1 ? Real(file.File).Size : file.Listed[0].Size);
        var allocated = expected.Sum(file => file.Listed.Length > 1 ? Real(file.File).Allocated : file.Listed[0].Allocated);

        for (var run = 0; run < 10; run++)
        {
            var seed = run;
            var lister = new OldListing(
                path =>
                {
                    if (path == Root)
                    {
                        var all = Enumerable.Range(0, folders).Select(folder => new NewEntry($"f{folder:00}", 0, 0, 0, EntryFlags.Folder)).ToArray();
                        new Random(seed).Shuffle(all);
                        return all;
                    }

                    var folder = int.Parse(path[^2..]);
                    Thread.Sleep(new Random(seed * folders + folder).Next(4));
                    return [.. Enumerable.Range(0, files).Where(file => Exists(folder, file)).Select(file => Listed(folder, file))];
                },
                (_, name, _) => Real(int.Parse(name)));
            var progress = new LastProgress();

            var result = await Scan(lister, progress);

            var tree = result.Tree;
            Assert.True(result.IsComplete);
            Assert.Equal((size, allocated), (tree.Size(FileTree.Root), tree.Allocated(FileTree.Root)));
            Assert.Equal((size, allocated), (progress.Value!.Bytes, result.FoundOnDisk));
            // only the names of files that can't be believed are read again, each of them once
            Assert.Equal(
                unsure.SelectMany(file => file.Folders.Select(folder => $@"{Root}\f{folder:00}\{file.File}")).Order(StringComparer.Ordinal),
                lister.ReadAlone.Order(StringComparer.Ordinal));
            var corrected = unsure.Select(file => $"{file.File}").ToHashSet();
            Assert.All(tree.Descendants(FileTree.Root).Where(i => corrected.Contains(tree.Name(i))), i =>
            {
                var real = Real(int.Parse(tree.Name(i)));
                Assert.Equal(
                    (real.Size, real.Allocated, real.Modified), (tree.Size(i), tree.Allocated(i), FileTree.ToSeconds(tree.Modified(i)!.Value)));
            });
        }
    }

    [Fact]
    public async Task One_readable_name_is_enough_and_without_any_the_size_is_unknown()
    {
        var lister = new OldListing(
            path => path == Root
                ? [new("a", 0, 0, 0, EntryFlags.Folder), new("b", 0, 0, 0, EntryFlags.Folder), File("plain", 1, 1000, 3)]
                : [File("half", path[^1] == 'a' ? 10 : 20, 1000, 1), File("none", path[^1] == 'a' ? 30 : 40, 1000, 2)],
            (folder, name, _) => name == "none" ? throw new UnauthorizedAccessException("text")
                : folder[^1] == 'b' ? null : File(name, 500, 2000, 1));

        var result = await Scan(lister);

        var tree = result.Tree;
        Assert.Equal(501, tree.Size(FileTree.Root));
        Assert.Equal(
            [(@"X:\r\a\none", IssueReason.AccessDenied), (@"X:\r\b\half", IssueReason.Vanished), (@"X:\r\b\none", IssueReason.AccessDenied)],
            result.Issues.Select(issue => (issue.Path, issue.Reason)).OrderBy(issue => issue.Path, StringComparer.Ordinal));
        var incomplete = tree.FindIncomplete();
        Assert.True(incomplete[FileTree.Root]);
        Assert.All(tree.Descendants(FileTree.Root).Where(i => !tree.IsFolder(i)), i =>
        {
            Assert.Equal(tree.Name(i) == "none", tree.HasUnknownSize(i));
            Assert.Equal(tree.Name(i) == "none", incomplete[i]);
            if (tree.Name(i) == "half")
                Assert.Equal(500, tree.Size(i));
        });
    }

    [Fact]
    public async Task A_name_that_was_replaced_says_nothing_about_the_file()
    {
        // both names of the last file are gone, one of them is a folder now
        var now = new Dictionary<string, NewEntry>
        {
            [@"X:\r\a\half"] = File("half", 9000, 5000, 99),
            [@"X:\r\b\half"] = File("half", 500, 2000, 1),
            [@"X:\r\a\none"] = File("none", 9000, 5000, 98),
            [@"X:\r\b\none"] = new("none", 0, 0, 5000, EntryFlags.Folder, 97),
        };
        var lister = new OldListing(
            path => path == Root
                ? [new("a", 0, 0, 0, EntryFlags.Folder), new("b", 0, 0, 0, EntryFlags.Folder)]
                : [File("half", path[^1] == 'a' ? 10 : 20, 1000, 1), File("none", path[^1] == 'a' ? 30 : 40, 1000, 2)],
            (folder, name, _) => now[$@"{folder}\{name}"]);

        var result = await Scan(lister);

        var tree = result.Tree;
        Assert.Equal(500, tree.Size(FileTree.Root));
        Assert.All(tree.Descendants(FileTree.Root).Where(i => !tree.IsFolder(i)), i =>
            Assert.Equal((tree.Name(i) == "half" ? 500 : 0, tree.Name(i) == "none"), (tree.Size(i), tree.HasUnknownSize(i))));
        Assert.Equal([@"X:\r\a\half", @"X:\r\a\none", @"X:\r\b\none"], result.Issues.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.All(result.Issues, issue => Assert.Equal((IssueReason.Vanished, "It was replaced while the scan was running."), (issue.Reason, issue.Detail)));
    }

    /// <summary>Files that are only stored online are never opened, so a second look says the same as the first.</summary>
    [Fact]
    public async Task The_latest_date_counts_when_a_second_look_does_not_help()
    {
        for (var run = 0; run < 20; run++)
        {
            // the scan starts with the folder listed last
            string[] folders = run % 2 == 0 ? ["a", "b"] : ["b", "a"];
            NewEntry Listed(string folder) => File("file", folder[^1] == 'a' ? 10 : 20, folder[^1] == 'a' ? 3000u : 2000u, 1, EntryFlags.CloudOnly);
            var lister = new OldListing(
                path => path == Root ? [.. folders.Select(name => new NewEntry(name, 0, 0, 0, EntryFlags.Folder))] : [Listed(path)],
                (folder, _, _) => Listed(folder));

            Assert.Equal(10, (await Scan(lister)).Tree.Size(FileTree.Root));
        }
    }

    [Fact]
    public Task Cancel_returns_within_a_second_while_a_name_is_read_again() => Timing.WithinASecondAsync(async () =>
    {
        using var stuck = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var lister = new OldListing(
            _ => [File("a", 10, 1000, 1), File("b", 20, 1000, 1), File("plain", 1, 1000, 2)],
            (_, name, _) =>
            {
                stuck.Set();
                // like a drive that doesn't answer
                release.Wait(TestContext.Current.CancellationToken);
                return File(name, 500, 2000, 1);
            });
        var scan = Scan(lister, cancel: cancel.Token);
        Assert.True(stuck.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        var time = await cancel.CancelAndTimeAsync(scan);

        var result = await scan;
        release.Set();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(result.Cancelled);
        Assert.False(result.IsComplete);
        Assert.Empty(result.Issues);
        Assert.Equal(1, result.Tree.Size(FileTree.Root));
        Assert.True(result.Tree.FindIncomplete()[FileTree.Root]);
        return time;
    });
}
