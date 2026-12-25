using System.IO.Compression;
using Sukod.Core;

namespace Sukod.Tests;

public class SavedScansTests
{
    private static readonly DateTimeOffset Started = new(2026, 6, 15, 12, 30, 0, TimeSpan.FromHours(8));

    internal static ScanResult Result(FileTree tree, params ScanIssue[] issues) => new()
    {
        Tree = tree,
        Issues = issues,
        Mode = AccessMode.Full,
        StartedAt = Started,
        Duration = TimeSpan.FromSeconds(12.5),
        Cancelled = true,
        HasSizeOnDisk = true,
        FoundOnDisk = 12345,
        Usage = new DriveUsage(1000, 400),
    };

    private static async Task<byte[]> Save(ScanResult scan)
    {
        using var stream = new MemoryStream();
        await SavedScans.SaveAsync(scan, stream, TestContext.Current.CancellationToken);
        return stream.ToArray();
    }

    private static Task<ScanResult> Load(byte[] bytes) =>
        SavedScans.LoadAsync(new MemoryStream(bytes), TestContext.Current.CancellationToken);

    private static void AssertSame(ScanResult expected, ScanResult actual)
    {
        Assert.Equal(expected.Issues, actual.Issues);
        Assert.Equal(
            (expected.Mode, expected.StartedAt, expected.StartedAt.Offset, expected.Duration, expected.Cancelled, expected.HasSizeOnDisk),
            (actual.Mode, actual.StartedAt, actual.StartedAt.Offset, actual.Duration, actual.Cancelled, actual.HasSizeOnDisk));
        Assert.Equal((expected.FoundOnDisk, expected.Usage), (actual.FoundOnDisk, actual.Usage));
        var (before, after) = (expected.Tree, actual.Tree);
        Assert.Equal((before.RootPath, before.Count), (after.RootPath, after.Count));
        for (var i = 0; i < before.Count; i++)
        {
            Assert.Equal(
                (before.Name(i), before.Parent(i), before.Flags(i), before.Modified(i), before.Children(i).Count),
                (after.Name(i), after.Parent(i), after.Flags(i), after.Modified(i), after.Children(i).Count));
            // the totals inside a deleted folder are of no use to anyone
            if (!before.Has(i, EntryFlags.Removed))
                Assert.Equal(
                    (before.Size(i), before.Allocated(i), before.FileCount(i), before.FolderCount(i)),
                    (after.Size(i), after.Allocated(i), after.FileCount(i), after.FolderCount(i)));
        }
    }

    [Fact]
    public async Task Everything_comes_back_also_after_deletions()
    {
        for (var seed = 0; seed < 10; seed++)
        {
            // these trees contain deleted files and folders
            var scan = Result(TreeQueriesTests.RandomTree(seed), new("/r/x \uD800 日本", IssueReason.InUse, "é"), new("/r", IssueReason.ReadError, ""));
            AssertSame(scan, await Load(await Save(scan)));
        }
    }

    [Fact]
    public async Task Odd_names_flags_and_empty_scans_come_back()
    {
        var tree = new FileTree(@"C:\");
        string[] names = ["é", "日本語 📁", "broken \uD800", new('ж', 255), " ", "a/b"];
        tree.AddChildren(
            FileTree.Root, [.. names.Select(name => new NewEntry(name, long.MaxValue / 100, 0, uint.MaxValue, EntryFlags.HardLinked | EntryFlags.ViewOnly))]);
        tree.AddFlags(FileTree.Root, EntryFlags.Unreadable);
        tree.Complete();
        var scan = Result(tree);
        AssertSame(scan, await Load(await Save(scan)));

        var empty = new ScanResult
        {
            Tree = new FileTree("/"), Issues = [], Mode = AccessMode.Standard, StartedAt = Started, Duration = default, FoundOnDisk = 0,
        };
        AssertSame(empty, await Load(await Save(empty)));
    }

    [Fact]
    public async Task Damaged_files_are_refused()
    {
        var scan = Result(TreeQueriesTests.RandomTree(1), new ScanIssue("/r/x", IssueReason.InUse, "text"));
        var good = await Save(scan);

        for (var length = 0; length < good.Length; length += 1 + length / 200)
            await Assert.ThrowsAsync<InvalidDataException>(() => Load(good[..length]));
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var bad = good.ToArray();
            bad[i < 50 ? i : random.Next(bad.Length)] ^= (byte)(1 << random.Next(8));
            try
            {
                // a few bits in the compression header mean nothing
                AssertSame(scan, await Load(bad));
            }
            catch (InvalidDataException)
            {
            }
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => Load("This is just some text file."u8.ToArray()));
    }

    [Fact]
    public async Task Wrong_values_behind_a_correct_checksum_never_crash()
    {
        const int header = 9;
        var good = await Save(Result(TreeQueriesTests.RandomTree(2), new ScanIssue("/r/x", IssueReason.InUse, "text")));
        using var plain = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(good[header..]), CompressionMode.Decompress))
            zlib.CopyTo(plain);
        var random = new Random(1);
        var refused = 0;
        for (var i = 0; i < 3000; i++)
        {
            var content = plain.ToArray();
            content[random.Next(i < 1500 ? 200 : content.Length)] = (byte)(random.Next(3) == 0 ? 255 : random.Next(256));
            using var bad = new MemoryStream();
            bad.Write(good.AsSpan(0, header));
            using (var zlib = new ZLibStream(bad, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(content);
            try
            {
                await Load(bad.ToArray());
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }

        Assert.InRange(refused, 500, 2999);
    }

    [Fact]
    public async Task Saving_and_loading_can_be_cancelled()
    {
        var scan = Result(TreeQueriesTests.RandomTree(1));
        var file = await Save(scan);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SavedScans.SaveAsync(scan, new MemoryStream(), cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SavedScans.LoadAsync(new MemoryStream(file), cancelled));
    }
}
