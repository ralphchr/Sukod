using System.Collections.Concurrent;
using Sukod.Core;

namespace Sukod.Tests;

public class DuplicateFinderTests
{
    private const int Big = 1_000_000;

    /// <summary>Content that is the same for the same seed. A middle byte can differ.</summary>
    private static byte[] Content(int size, int seed, bool changeMiddle = false)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        if (changeMiddle)
            bytes[size / 2]++;
        return bytes;
    }

    private static FileTree Tree(params (string Name, long Size, EntryFlags Flags)[] files)
    {
        var tree = new FileTree("/r");
        tree.AddChildren(FileTree.Root, files.Select(f => new NewEntry(f.Name, f.Size, f.Size, 0, f.Flags)).ToArray());
        tree.Complete();
        return tree;
    }

    private static FakeLister Reader(Func<string, Stream> open) =>
        new((_, _, _, _) => throw new NotSupportedException()) { Open = path => open(path[3..]) };

    private static Task<DuplicateResult> Find(
        FileTree tree, IFileLister reader, IProgress<DuplicateProgress>? progress = null, CancellationToken? cancel = null) =>
        DuplicateFinder.FindAsync(tree, reader, progress, cancel ?? TestContext.Current.CancellationToken);

    private static string[] Names(FileTree tree, DuplicateGroup group) => group.Files.Select(tree.Name).Order().ToArray();

    [Fact]
    public async Task Finds_equal_files_on_disk_with_the_most_wasted_space_first()
    {
        using var folder = new TestFolder();
        void Write(string name, byte[] content)
        {
            folder.File(name, 0);
            File.WriteAllBytes(Path.Join(folder.Path, name), content);
        }

        Write("small1", Content(100, 1));
        Write(@"sub\small2", Content(100, 1));
        Write(@"sub\small3", Content(100, 1));
        Write("small other", Content(100, 2));
        Write("big1", Content(Big, 3));
        Write(@"sub\big2", Content(Big, 3));
        Write("same ends only", Content(Big, 3, changeMiddle: true));
        Write("alone", Content(77, 4));
        Write("empty1", []);
        Write("empty2", []);
        var reader = new PortableLister();
        var tree = (await Scanner.ScanAsync(
            new ScanRequest(folder.Path, AccessMode.Standard, reader), null, TestContext.Current.CancellationToken)).Tree;

        var result = await Find(tree, reader);

        Assert.Equal((0, 0, false), (result.Issues.Count, result.Skipped.Count, result.Cancelled));
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(["big1", "big2"], Names(tree, result.Groups[0]));
        Assert.Equal(["small1", "small2", "small3"], Names(tree, result.Groups[1]));
        Assert.Equal((Big, 200), (result.Groups[0].Wasted, result.Groups[1].Wasted));
    }

    [Theory]
    [InlineData(131_072)]
    [InlineData(131_073)]
    public async Task One_different_byte_in_the_middle_is_found_at_the_partial_hash_limit(int size)
    {
        var tree = Tree(("a", size, 0), ("b", size, 0), ("different", size, 0));

        var result = await Find(tree, Reader(name => new MemoryStream(Content(size, 1, changeMiddle: name == "different"))));

        Assert.Equal(["a", "b"], Names(tree, Assert.Single(result.Groups)));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task Files_that_must_not_be_read_are_never_opened()
    {
        var tree = Tree(
            ("a", 10, 0), ("b", 10, EntryFlags.HardLinked), ("copy", 10, EntryFlags.HardLinkCopy), ("link", 10, EntryFlags.Link),
            ("cloud1", 10, EntryFlags.CloudOnly), ("cloud2", 10, EntryFlags.CloudOnly | EntryFlags.Hidden), ("gone", 10, 0),
            ("unique", 11, 0), ("view only", 10, EntryFlags.ViewOnly), ("one of two", 12, 0), ("other", 12, EntryFlags.ViewOnly));
        tree.Remove(7);
        var opened = new ConcurrentBag<string>();

        var result = await Find(tree, Reader(name =>
        {
            opened.Add(name);
            return new MemoryStream(new byte[10]);
        }));

        Assert.Equal(["a", "b"], opened.Order());
        Assert.Equal(["a", "b"], Names(tree, Assert.Single(result.Groups)));
        // each is listed, also when it was the only other one of its size
        Assert.Equal(["cloud1", "cloud2", "other", "view only"], result.Skipped.Select(tree.Name).Order());
    }

    [Theory]
    [InlineData(@"D:\", @"$RECYCLE.BIN\S-1-5-21\$R1.jpg")]
    [InlineData(@"D:\", @"$recycle.bin\S-1-5-21\$R2\deeper\photo.jpg")]
    [InlineData(@"D:\", @"Recycler\S-1-5-21\Dd1.jpg")]
    [InlineData(@"D:\", @".Trash-1000\files\photo.jpg")]
    [InlineData("/storage/emulated/0", "Android/.Trash/photo.jpg")]
    [InlineData("/storage/emulated/0", ".trashes/501/photo.jpg")]
    [InlineData("/storage/emulated/0", "DCIM/.trashed-1798000000-photo.jpg")]
    [InlineData("/storage/emulated/0", "DCIM/.Trashed-1798000000-album/photo.jpg")]
    [InlineData("/storage/emulated/0", "Download/.pending-1798000000-photo.jpg")]
    public async Task What_is_in_the_trash_is_no_copy(string root, string trash)
    {
        foreach (var trashFirst in new[] { true, false })
        {
            // all files have the same size and date
            var (alone, twins) = (Paths(root, trashFirst, trash, "photo.jpg"), Paths(root, trashFirst, trash, "photo.jpg", "copy.jpg"));

            var (result, opened) = await FindEqual(alone);
            Assert.Empty(result.Groups);
            Assert.Empty(opened);
            Assert.Equal([trash], result.Skipped.Select(file => Relative(alone, file)));

            (result, opened) = await FindEqual(twins);
            Assert.Equal(["copy.jpg", "photo.jpg"], Names(twins, Assert.Single(result.Groups)));
            Assert.Equal(["copy.jpg", "photo.jpg"], opened.Select(path => path[^path.Split('/', '\\')[^1].Length..]).Order());
            Assert.Equal([trash], result.Skipped.Select(file => Relative(twins, file)));
        }
    }

    [Theory]
    [InlineData(@"D:\$Recycle.Bin\S-1-5-21", "$R1.jpg", 2)]
    [InlineData("/storage/emulated/0/.Trash", "photo.jpg", 2)]
    [InlineData(@"D:\", @"$Recycle.Bin2\photo 2.jpg", 0)]
    [InlineData(@"D:\", @"Trash\photo 2.jpg", 0)]
    [InlineData("/storage/emulated/0", "DCIM/trashed-1-photo.jpg", 0)]
    [InlineData("/storage/emulated/0", "DCIM/.Trash", 0)]
    public async Task Only_real_trash_is_left_out(string root, string name, int skipped)
    {
        var (result, _) = await FindEqual(Paths(root, false, name, "photo.jpg"));

        Assert.Equal((skipped, 1 - skipped / 2), (result.Skipped.Count, result.Groups.Count));
    }

    [Theory]
    [InlineData(@"$Recycle.Bin\S-1-5-21", false, true)]
    // the name of the Recycle Bin is short already
    [InlineData(".Trash-1000", true, true)]
    [InlineData("Not a bin", false, false)]
    public async Task Another_path_into_the_trash_leads_to_trash(string name, bool shortName, bool isTrash)
    {
        using var folder = new TestFolder();
        folder.File($@"{name}\one.jpg", 10);
        folder.File($@"{name}\two.jpg", 10);
        var root = shortName ? TestFolder.ShortPath(folder.Folder(name)) : folder.Junction("link", folder.Folder(name));
        Assert.DoesNotContain(name, root);
        var reader = new PortableLister();
        var tree = (await Scanner.ScanAsync(new ScanRequest(root, AccessMode.Standard, reader), null, TestContext.Current.CancellationToken)).Tree;

        var result = await Find(tree, reader);

        Assert.Equal(isTrash ? (0, 2) : (1, 0), (result.Groups.Count, result.Skipped.Count));
    }

    /// <summary>A tree with these files, each 10 bytes and just as old. The first one can come before or after the others.</summary>
    private static FileTree Paths(string root, bool firstFirst, params string[] files)
    {
        var tree = new FileTree(root);
        var top = files.Select(file => file.Split(tree.Separator)).ToArray();
        if (!firstFirst)
            Array.Reverse(top);
        var first = tree.AddChildren(FileTree.Root, top.Select(parts => Entry(parts, 0)).ToArray());
        for (var i = 0; i < top.Length; i++)
        {
            for (var (depth, folder) = (1, first + i); depth < top[i].Length; depth++)
                folder = tree.AddChildren(folder, [Entry(top[i], depth)]);
        }

        tree.Complete();
        return tree;

        static NewEntry Entry(string[] parts, int depth) =>
            depth < parts.Length - 1 ? new(parts[depth], 0, 0, 1000, EntryFlags.Folder) : new(parts[depth], 10, 10, 1000, 0);
    }

    private static string Relative(FileTree tree, int file) => tree.FullPath(file)[tree.RootPath.Length..].TrimStart(tree.Separator);

    private static async Task<(DuplicateResult Result, string[] Opened)> FindEqual(FileTree tree)
    {
        var opened = new ConcurrentBag<string>();
        var reader = new FakeLister((_, _, _, _) => throw new NotSupportedException())
        {
            Open = path =>
            {
                opened.Add(path);
                return new MemoryStream(new byte[10]);
            },
        };
        return (await Find(tree, reader), [.. opened]);
    }

    [Fact]
    public async Task Files_that_changed_or_fail_are_reported_and_left_out()
    {
        string[] names = ["good1", "good2", "shorter", "longer", "locked", "late change"];
        var tree = Tree([.. names.Select(name => (name, (long)Big, EntryFlags.None))]);
        var opens = new ConcurrentDictionary<string, int>();

        var result = await Find(tree, Reader(name => name switch
        {
            "shorter" => new MemoryStream(Content(Big, 1)[..^1]),
            "longer" => new MemoryStream([.. Content(Big, 1), 0]),
            "locked" => throw new IOException("in use", unchecked((int)0x80070020)),
            // passes the partial hash and changes before the full one
            "late change" when opens.AddOrUpdate(name, 1, (_, n) => n + 1) > 1 => new MemoryStream(),
            _ => new MemoryStream(Content(Big, 1)),
        }));

        Assert.Equal(["good1", "good2"], Names(tree, Assert.Single(result.Groups)));
        Assert.Equal(
            [("/r/late change", IssueReason.ReadError), ("/r/locked", IssueReason.InUse),
                ("/r/longer", IssueReason.ReadError), ("/r/shorter", IssueReason.ReadError)],
            result.Issues.Select(i => (i.Path, i.Reason)).Order());
        Assert.False(result.Cancelled);
    }

    [Fact]
    public async Task Files_without_a_known_size_are_reported()
    {
        var tree = new FileTree("/r");
        tree.AddChildren(FileTree.Root,
        [
            new("a", 10, 10, 1, 0), new("b", 10, 10, 1, 0), new("no details", 0, 0, 0, 0), new("empty", 0, 0, 1, 0),
            new("link", 0, 0, 0, EntryFlags.Link), new("gone", 0, 0, 0, 0),
        ]);
        tree.Complete();
        tree.Remove(6);

        var result = await Find(tree, Reader(_ => new MemoryStream(new byte[10])));

        Assert.Equal(["a", "b"], Names(tree, Assert.Single(result.Groups)));
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("/r/no details", IssueReason.ReadError), (issue.Path, issue.Reason));
        Assert.Contains("size", issue.Detail);
    }

    [Fact]
    public async Task Streams_that_can_only_be_read_in_order_give_the_same_result()
    {
        var tree = Tree(("file", Big, 0), ("pipe", Big, 0), ("other pipe", Big, 0));

        var result = await Find(tree, Reader(name => name switch
        {
            "file" => new MemoryStream(Content(Big, 1)),
            "pipe" => new Pipe(Content(Big, 1)),
            _ => new Pipe(Content(Big, 2)),
        }));

        Assert.Empty(result.Issues);
        Assert.Equal(["file", "pipe"], Names(tree, Assert.Single(result.Groups)));
    }

    [Fact]
    public Task Cancel_returns_within_a_second_with_the_groups_found_so_far() => Timing.WithinASecondAsync(async () =>
    {
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        using var stuck = new CountdownEvent(2);
        var returned = 0;
        var tree = Tree(("a", 10, 0), ("b", 10, 0), ("stuck1", 20, 0), ("stuck2", 20, 0));
        var last = new ConcurrentQueue<DuplicateProgress>();
        var search = Find(tree, Reader(name =>
        {
            if (!name.StartsWith("stuck"))
                return new MemoryStream(new byte[10]);
            stuck.Signal();
            release.Wait(TestContext.Current.CancellationToken);
            Interlocked.Increment(ref returned);
            throw new IOException("late");
        }), new DirectProgress(last.Enqueue), cancel.Token);

        Assert.True(stuck.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(SpinWait.SpinUntil(() => last.LastOrDefault()?.FilesDone == 2, TimeSpan.FromSeconds(10)));
        var time = await cancel.CancelAndTimeAsync(search);
        var result = await search;

        release.Set();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref returned) == 2, TimeSpan.FromSeconds(10)));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(result.Cancelled);
        Assert.Equal(["a", "b"], Names(tree, Assert.Single(result.Groups)));
        Assert.Empty(result.Issues);
        return time;
    });

    [Fact]
    public async Task Progress_goes_through_all_stages()
    {
        var tree = Tree(("a", Big, 0), ("b", Big, 0), ("c", Big, 0));
        var reports = new List<DuplicateProgress>();

        await Find(tree, Reader(name => new MemoryStream(Content(Big, name == "c" ? 1 : 2))), new DirectProgress(reports.Add));

        Assert.Equal(new DuplicateProgress(DuplicateStage.Sizes, 0, 3, 0), reports[0]);
        const int partial = 3 * 2 * (1 << 16);
        Assert.Contains(new DuplicateProgress(DuplicateStage.PartialHash, 3, 3, partial), reports);
        Assert.Equal(new DuplicateProgress(DuplicateStage.FullHash, 2, 2, partial + 2 * Big), reports[^1]);
    }

    private sealed class DirectProgress(Action<DuplicateProgress> report) : IProgress<DuplicateProgress>
    {
        public void Report(DuplicateProgress value) => report(value);
    }

    private sealed class Pipe(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();

        // a pipe also returns less than asked for
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 4097));
    }
}
