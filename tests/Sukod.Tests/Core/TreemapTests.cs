using System.Diagnostics;
using Sukod.Core;

namespace Sukod.Tests;

public class TreemapTests
{
    private const double Smallest = 10;

    private static NewEntry File(string name, long size, EntryFlags flags = 0, UInt128 id = default) => new(name, size, size, 1, flags, id);

    private static NewEntry Folder(string name, EntryFlags flags = 0) => new(name, 0, 0, 1, flags | EntryFlags.Folder);

    private static FileTree Flat(params NewEntry[] entries)
    {
        var tree = new FileTree("/");
        tree.AddChildren(FileTree.Root, entries);
        tree.Complete();
        return tree;
    }

    private static IReadOnlyList<TreemapTile> LayOut(
        FileTree tree, double width = 1000, double height = 600, EntryFilter? filter = null, Func<int, bool>? isIncomplete = null,
        int most = int.MaxValue) =>
        Treemap.LayOut(Content(tree, filter, isIncomplete), FileTree.Root, width, height, Smallest, most, TestContext.Current.CancellationToken);

    private static FolderContent Content(FileTree tree, EntryFilter? filter = null, Func<int, bool>? isIncomplete = null) =>
        new(tree, filter ?? EntryFilter.Everything, isIncomplete ?? (_ => false), TestContext.Current.CancellationToken);

    private static bool IsInside(TreemapTile inner, TreemapTile outer) =>
        inner.X >= outer.X - 1e-6 && inner.Y >= outer.Y - 1e-6
        && inner.X + inner.Width <= outer.X + outer.Width + 1e-6 && inner.Y + inner.Height <= outer.Y + outer.Height + 1e-6;

    private static bool Overlap(TreemapTile a, TreemapTile b) =>
        Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X) > 1e-6
        && Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) > 1e-6;

    /// <summary>Checks a layout against the tree itself, folder by folder.</summary>
    private static void Check(FileTree tree, IReadOnlyList<TreemapTile> tiles, double width, double height, EntryFilter filter)
    {
        var sizes = TreeQueries.FilteredSizes(tree, filter, cancel: TestContext.Current.CancellationToken);
        var frame = new TreemapTile(FileTree.Root, 0, 0, 0, width, height, sizes[FileTree.Root], 0, null);
        var folders = tiles.Where(tile => !tile.IsGroup).Append(frame).ToDictionary(tile => tile.Index);
        foreach (var inFolder in tiles.GroupBy(tile => tile.IsGroup ? tile.Index : tree.Parent(tile.Index)))
        {
            var (folder, content) = (folders[inFolder.Key], inFolder.ToList());
            var (first, count) = tree.Children(folder.Index);
            var shown = Enumerable.Range(first, count).Count(i => sizes[i] > 0 || TreeQueries.Matches(tree, i, filter));

            // nothing is left out: every entry has a tile or is counted in the one group
            Assert.Equal(shown, content.Sum(tile => tile.IsGroup ? tile.Grouped : 1));
            Assert.InRange(content.Count(tile => tile.IsGroup), 0, 1);
            Assert.Equal(folder.Size, content.Sum(tile => tile.Size));

            for (var i = 0; i < content.Count; i++)
            {
                var tile = content[i];
                Assert.Equal(folder.Depth + 1, tile.Depth);
                Assert.True(IsInside(tile, folder), $"{tile} is not inside {folder}");
                Assert.Equal(tile.Size * (width * height) / sizes[FileTree.Root], tile.Width * tile.Height, 1e-3);
                for (var other = i + 1; other < content.Count; other++)
                    Assert.False(Overlap(tile, content[other]), $"{tile} overlaps {content[other]}");
            }
        }
    }

    [Fact]
    public void Areas_match_sizes_without_gaps_or_overlaps()
    {
        EntryFilter[] filters =
        [
            EntryFilter.Everything, new() { Exclude = EntryFlags.Hidden }, new() { Category = FileCategory.Pictures },
            new() { MinSize = 200 },
        ];
        var groups = 0;
        for (var seed = 0; seed < 12; seed++)
        {
            // has deleted entries, hard links, links, hidden folders and empty files
            var tree = TreeQueriesTests.RandomTree(seed);
            foreach (var filter in filters)
            {
                foreach (var (width, height) in new[] { (1000d, 600d), (320d, 900d), (90d, 45d) })
                {
                    if (TreeQueries.FilteredSizes(tree, filter, cancel: TestContext.Current.CancellationToken)[FileTree.Root] == 0)
                        continue;
                    var tiles = LayOut(tree, width, height, filter);
                    Check(tree, tiles, width, height, filter);
                    groups += tiles.Count(tile => tile.IsGroup);
                }
            }
        }

        Assert.True(groups > 50, $"only {groups} groups");
    }

    [Fact]
    public void Tiles_are_close_to_squares_and_start_with_the_biggest()
    {
        var tiles = LayOut(Flat([.. Enumerable.Range(1, 100).Select(i => File($"{i}", 1000 + i * 10))]));

        Assert.Equal(100, tiles.Count);
        Assert.Equal(tiles.OrderByDescending(tile => tile.Size), tiles);
        Assert.All(tiles, tile => Assert.InRange(tile.Width / tile.Height, 1 / 2.5, 2.5));
    }

    [Fact]
    public void Folders_without_content_have_no_tiles()
    {
        Assert.Empty(LayOut(Flat()));
        Assert.Empty(LayOut(Flat(File("file", 5)), filter: new EntryFilter { Text = "other" }));
    }

    [Fact]
    public void Entries_without_a_size_are_still_counted()
    {
        // nothing else to show, so they fill the frame
        var all = Assert.Single(LayOut(Flat(File("a", 0), File("b", 0), Folder("c"))));
        Assert.Equal(new TreemapTile(FileTree.Root, 1, 0, 0, 1000, 600, 0, 3, null), all);

        var tiles = LayOut(Flat(File("a", 0), File("big", 7), File("b", 0)));
        Assert.Equal((2, 1000d, 600d), (tiles[0].Index, tiles[0].Width, tiles[0].Height));
        Assert.Equal((2, 0L, 0d), (tiles[1].Grouped, tiles[1].Size, tiles[1].Width * tiles[1].Height));
    }

    [Theory]
    [InlineData(4, 600)]
    [InlineData(600, 4)]
    public void Entries_in_a_strip_too_narrow_to_hit_share_one_tile(double width, double height)
    {
        var tree = Flat([.. Enumerable.Range(0, 5).Select(i => File($"{i}", 1))]);

        Assert.Equal(new TreemapTile(FileTree.Root, 1, 0, 0, width, height, 5, 5, FileCategory.Other), Assert.Single(LayOut(tree, width, height)));
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(600, 0)]
    [InlineData(600, -20)]
    public void Without_any_room_everything_is_still_counted(double width, double height)
    {
        var tile = Assert.Single(LayOut(Flat(File("a", 5), File("b", 2)), width, height));

        Assert.Equal((2, 7L, 0d), (tile.Grouped, tile.Size, tile.Width * tile.Height));
    }

    [Fact]
    public void No_tile_of_its_own_is_too_thin_to_hit()
    {
        // one file of 4%, a few that are just large enough, and very many that aren't
        var tree = Flat(
            [File("large", 170_000), .. Enumerable.Range(0, 12).Select(i => File($"{i}", 1500)), .. Enumerable.Range(0, 100_000).Select(i => File($"tiny {i}", 40))]);
        var tiles = LayOut(tree, 928, 460);
        Assert.Equal(100_013, tiles.Sum(tile => Math.Max(tile.Grouped, 1)));
        Assert.All(tiles, tile => Assert.True(tile.IsGroup || Math.Min(tile.Width, tile.Height) >= Smallest / 2, $"{tile}"));

        var random = new Random(5);
        var single = 0;
        for (var round = 0; round < 300; round++)
        {
            // from equal sizes to a few that hold nearly everything
            var steep = random.NextDouble() * 6;
            tree = Flat([.. Enumerable.Range(0, random.Next(1, 400)).Select(i => File($"{i}", (long)(1e6 * Math.Pow(random.NextDouble(), steep))))]);
            tiles = LayOut(tree, random.Next(20, 1500), random.Next(20, 1500));
            single += tiles.Count(tile => !tile.IsGroup);
            Assert.All(tiles, tile => Assert.True(tile.IsGroup || Math.Min(tile.Width, tile.Height) >= Smallest / 2, $"round {round}: {tile}"));
        }

        Assert.True(single > 20_000, $"only {single} tiles");
    }

    [Fact]
    public void Only_the_biggest_entries_get_a_tile_when_there_are_too_many()
    {
        var tree = new FileTree("/");
        var folder = tree.AddChildren(FileTree.Root, [.. Enumerable.Range(1, 300).Select(i => File($"{i}", 1000 + i)), Folder("inside")]) + 300;
        tree.AddChildren(folder, [.. Enumerable.Range(1, 300).Select(i => File($"{i}", 1000))]);
        tree.Complete();

        var tiles = LayOut(tree, 1000, 600, most: 100);

        Check(tree, tiles, 1000, 600, EntryFilter.Everything);
        var direct = tiles.TakeWhile(tile => tile.Depth == 1).ToArray();
        Assert.InRange(direct.Length, 90, 101);
        Assert.Equal(folder, direct[0].Index);
        Assert.Equal(Enumerable.Range(1, direct.Length - 2).Select(i => 301 - i), direct[1..^1].Select(tile => tile.Index));
        Assert.Equal((301 - direct.Length + 1, true), (direct[^1].Grouped, direct[^1].IsGroup));
        // the ones further inside are only drawn, so there can be more
        Assert.Equal(300, tiles.Count(tile => tile.Depth == 2));
    }

    [Fact]
    public void Hidden_and_system_entries_are_included()
    {
        var tree = Flat(File("hidden", 100, EntryFlags.Hidden), File("system", 100, EntryFlags.System | EntryFlags.Protected), File("a", 100));

        Assert.Equal([1, 2, 3], LayOut(tree).Select(tile => tile.Index));
        Assert.Equal([2, 3], LayOut(tree, filter: new EntryFilter { Exclude = EntryFlags.Hidden }).Select(tile => tile.Index));
    }

    [Fact]
    public void Nothing_is_shown_inside_a_folder_that_the_filter_leaves_out()
    {
        var tree = new FileTree("/");
        var hidden = tree.AddChildren(FileTree.Root, [Folder("hidden", EntryFlags.Hidden), File("a", 5)]);
        var inside = tree.AddChildren(hidden, [Folder("inside"), File("b", 5), File("c", 0)]);
        tree.AddChildren(inside, [File("d", 5), File("e", 0)]);
        tree.Complete();
        var filter = new EntryFilter { Exclude = EntryFlags.Hidden };
        var cancel = TestContext.Current.CancellationToken;

        foreach (var folder in new[] { hidden, inside })
        {
            Assert.Empty(Treemap.LayOut(Content(tree, filter), folder, 1000, 600, Smallest, int.MaxValue, cancel));
            Assert.Empty(ChildShares.Of(Content(tree, filter), folder, 6, cancel));
            Assert.NotEmpty(Treemap.LayOut(Content(tree), folder, 1000, 600, Smallest, int.MaxValue, cancel));
        }

        Assert.Equal([hidden + 1], LayOut(tree, filter: filter).Select(tile => tile.Index));
    }

    [Fact]
    public void Tiles_say_what_most_of_their_content_is()
    {
        var tree = new FileTree("/");
        var first = tree.AddChildren(FileTree.Root,
            [Folder("large"), Folder("small"), File("film.mp4", 3000), File("a.txt", 40), File("b.jpg", 20), File("c.jpg", 90, EntryFlags.HardLinkCopy)]);
        tree.AddChildren(first, [File("photo.jpg", 1600), File("song.mp3", 900)]);
        // less than twice the smallest tile, so it stays closed
        tree.AddChildren(first + 1, [File("song.mp3", 200), File("photo.jpg", 100), File("photo2.jpg", 150), File("other.jpg", 50, EntryFlags.Hidden)]);
        tree.Complete();

        (string, FileCategory?)[] Categories(EntryFilter filter) =>
            [.. LayOut(tree, 100, 60, filter).Select(tile => (tile.IsGroup ? "group" : tree.Name(tile.Index), tile.Category))];
        Assert.Equal(
            [
                ("film.mp4", FileCategory.Videos), ("large", null), ("small", FileCategory.Pictures), ("group", FileCategory.Documents),
                ("photo.jpg", FileCategory.Pictures), ("song.mp3", FileCategory.Audio),
            ],
            Categories(EntryFilter.Everything));
        Assert.Contains(("small", FileCategory.Audio), Categories(new EntryFilter { Exclude = EntryFlags.Hidden, MinSize = 101 }));
    }

    [Fact]
    public void Links_are_not_opened_and_other_names_take_no_space()
    {
        var tree = Flat(File("file", 100, EntryFlags.HardLinked), File("again", 100, EntryFlags.HardLinkCopy), Folder("link", EntryFlags.Link));

        var tiles = LayOut(tree);

        Assert.Equal(1, tiles[0].Index);
        Assert.Equal((2, 0L), (tiles[1].Grouped, tiles[1].Size));
    }

    [Fact]
    public async Task One_huge_file_and_a_million_tiny_ones_are_quick()
    {
        const int count = 1_000_000;
        var tree = Flat([File("huge", 3L * count), .. Enumerable.Range(0, count).Select(i => File($"{i}", 1))]);

        IReadOnlyList<TreemapTile> tiles = [];
        // looking at every name shows how fast the PC is at the moment; the first look is slow and would allow too much
        var look = () => Enumerable.Range(0, tree.Count).CountBy(i => TreeQueries.CategoryOf(tree.Name(i))).Single().Value;
        Assert.Equal(tree.Count, look());
        await Timing.CheckAsync(() =>
        {
            var clock = Stopwatch.StartNew();
            look();
            var once = clock.Elapsed;
            clock.Restart();
            tiles = LayOut(tree);
            return Task.FromResult((clock.Elapsed < once * 5, $"{clock.ElapsedMilliseconds} ms, one look {once.TotalMilliseconds:0} ms"));
        });

        Assert.Equal((1, 3L * count, 750d), (tiles[0].Index, tiles[0].Size, tiles[0].Width));
        Assert.Equal(new TreemapTile(FileTree.Root, 1, 750, 0, 250, 600, count, count, FileCategory.Other), tiles[1]);

        using var cancel = new CancellationTokenSource(1);
        Assert.Throws<OperationCanceledException>(() =>
        {
            for (var i = 0; i < 100; i++)
                Treemap.LayOut(Content(tree), FileTree.Root, 1000, 600, Smallest, int.MaxValue, cancel.Token);
        });
    }

    [Fact]
    public void Adding_up_the_sizes_for_a_filter_can_be_cancelled()
    {
        var tree = Flat([.. Enumerable.Range(0, 10_000).Select(i => File($"{i}.jpg", 1))]);

        Assert.Throws<OperationCanceledException>(
            () => new FolderContent(tree, new EntryFilter { MinSize = 1 }, _ => false, new CancellationToken(true)));
    }

    [Fact]
    public void Very_deep_folders_are_laid_out()
    {
        const int levels = 20_000;
        var tree = new FileTree("/");
        var folder = FileTree.Root;
        for (var i = 0; i < levels; i++)
            folder = tree.AddChildren(folder, [Folder("d")]);
        tree.AddChildren(folder, [File("file", 1)]);
        tree.Complete();

        var tiles = LayOut(tree);

        Assert.Equal(levels + 1, tiles.Count);
        Assert.Equal(new TreemapTile(levels + 1, levels + 1, 0, 0, 1000, 600, 1, 0, FileCategory.Other), tiles[^1]);
    }

    [Fact]
    public void A_pie_has_the_biggest_entries_and_one_part_for_the_others()
    {
        var tree = new FileTree("/");
        var first = tree.AddChildren(FileTree.Root, [Folder("mixed"), File("b.jpg", 50), Folder("empty"), File("c.mp3", 20), File("d.mp3", 10)]);
        tree.AddChildren(first, [File("a.txt", 100), File("b.mp4", 300), File("c.mp4", 0)]);
        tree.Complete();

        IReadOnlyList<ChildShare> Shares(int count, EntryFilter? filter = null) =>
            ChildShares.Of(Content(tree, filter), FileTree.Root, count, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                new(first, 400, 0, FileCategory.Videos), new(first + 1, 50, 0, FileCategory.Pictures),
                new(FileTree.Root, 30, 3, FileCategory.Audio),
            ],
            Shares(2));
        // the empty folder is counted, whatever the number of parts
        Assert.Equal(new ChildShare(FileTree.Root, 0, 1, null), Shares(10)[^1]);
        Assert.Equal([new(first, 100, 0, FileCategory.Documents)], Shares(2, new EntryFilter { Category = FileCategory.Documents }));
        Assert.Empty(ChildShares.Of(Content(Flat()), FileTree.Root, 3, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void A_group_is_incomplete_when_any_of_its_entries_is(int incomplete)
    {
        var tree = Flat(File("big", 1000), File("large", 900), File("a", 0), File("b", 0), File("c", 0, EntryFlags.Hidden));
        bool IsIncomplete(int index) => index == incomplete;

        bool[] expected = [incomplete == 1, false, incomplete >= 3];
        Assert.Equal(expected, LayOut(tree, isIncomplete: IsIncomplete).Select(tile => tile.IsIncomplete));
        Assert.Equal(expected, ChildShares.Of(Content(tree, null, IsIncomplete), FileTree.Root, 2, TestContext.Current.CancellationToken)
            .Select(share => share.IsIncomplete));
        // what the filter hides isn't part of the group
        Assert.False(LayOut(tree, filter: new EntryFilter { Exclude = EntryFlags.Hidden }, isIncomplete: index => index == 5)[^1].IsIncomplete);
    }
}
