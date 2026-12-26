using Sukod.Core;

namespace Sukod.Tests;

public class TreeQueriesTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static NewEntry File(string name, long size, EntryFlags flags = EntryFlags.None, DateTime? modified = null) =>
        new(name, size, size + 1, modified is { } date ? FileTree.ToSeconds(date) : 0, flags);

    private static NewEntry Folder(string name, EntryFlags flags = EntryFlags.None) =>
        new(name, 0, 0, 0, flags | EntryFlags.Folder);

    private static FileTree Flat(params NewEntry[] entries)
    {
        var tree = new FileTree(@"X:\");
        tree.AddChildren(FileTree.Root, entries);
        tree.Complete();
        return tree;
    }

    private static string[] Names(FileTree tree, IEnumerable<int> indexes) => indexes.Select(tree.Name).ToArray();

    private static string[] Search(FileTree tree, EntryFilter filter) =>
        Names(tree, TreeQueries.Search(tree, filter, SortBy.Name, false, default));

    /// <summary>A tree with every kind of flag at random places, and some entries removed.</summary>
    internal static FileTree RandomTree(int seed)
    {
        var random = new Random(seed);
        EntryFlags[] flags =
            [EntryFlags.None, EntryFlags.None, EntryFlags.None, EntryFlags.Hidden, EntryFlags.System,
                EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected, EntryFlags.HardLinkCopy];
        string[] extensions = [".jpg", ".MP4", ".txt", ".zip", "", ".unknown"];
        var tree = new FileTree("/r");
        var folders = new Queue<int>([FileTree.Root]);
        for (var added = 0; folders.TryDequeue(out var folder) && added < 400; added++)
        {
            var entries = Enumerable.Range(0, random.Next(folder == FileTree.Root ? 6 : 0, 12)).Select(i => random.Next(3) == 0 || i == 0
                ? Folder($"d{i}", flags[random.Next(6)])
                : File($"f{i}{extensions[random.Next(6)]}", random.Next(1, 1 << random.Next(1, 30)), flags[random.Next(7)],
                    random.Next(5) == 0 ? null : Now.AddDays(-random.Next(1000)))).ToArray();
            var first = tree.AddChildren(folder, entries);
            for (var i = 0; i < entries.Length; i++)
            {
                if ((entries[i].Flags & EntryFlags.Folder) != 0)
                    folders.Enqueue(first + i);
            }
        }

        tree.Complete();
        for (var i = 0; i < 10; i++)
            tree.Remove(random.Next(1, tree.Count));
        return tree;
    }

    // the definition of a filter, written without any regard for speed
    private static bool ShouldMatch(FileTree tree, int index, EntryFilter filter)
    {
        for (var i = index; i > 0; i = tree.Parent(i))
        {
            if (tree.Has(i, filter.Exclude | EntryFlags.Removed))
                return false;
        }

        var around = EntryFlags.None;
        for (var i = tree.Parent(index); i > 0; i = tree.Parent(i))
            around |= tree.Flags(i) & (EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected);
        return (filter.Require == 0 || ((tree.Flags(index) | around) & filter.Require) != 0)
            && (filter.Text is null || tree.Name(index).Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
            && (filter.Category is null || (!tree.IsFolder(index) && TreeQueries.CategoryOf(tree.Name(index)) == filter.Category))
            && ((filter.MinSize ?? filter.MaxSize) is null || tree.IsFolder(index) || tree.Size(index) != 0 || tree.Modified(index) is not null)
            && tree.Size(index) >= (filter.MinSize ?? 0) && tree.Size(index) <= (filter.MaxSize ?? long.MaxValue)
            && (filter.ModifiedAfter is null || tree.Modified(index) >= filter.ModifiedAfter)
            && (filter.ModifiedBefore is null || tree.Modified(index) < filter.ModifiedBefore);
    }

    public static TheoryData<EntryFilter> Filters =>
    [
        EntryFilter.Everything,
        new EntryFilter { Exclude = EntryFlags.Hidden },
        new EntryFilter { Exclude = EntryFlags.Hidden | EntryFlags.System, MinSize = 1000 },
        new EntryFilter { Require = EntryFlags.Hidden | EntryFlags.System, MaxSize = 100_000 },
        new EntryFilter { Require = EntryFlags.Hidden | EntryFlags.HardLinkCopy, Exclude = EntryFlags.System },
        new EntryFilter { Category = FileCategory.Videos, ModifiedAfter = Now.AddDays(-400), ModifiedBefore = Now.AddDays(-100) },
        new EntryFilter { Text = "F1", Exclude = EntryFlags.HardLinkCopy },
    ];

    [Theory]
    [MemberData(nameof(Filters), DisableDiscoveryEnumeration = true)]
    public void All_questions_agree_with_the_filter_on_random_trees(EntryFilter filter)
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var tree = RandomTree(seed);
            var folder = seed % 2 == 0 ? FileTree.Root : tree.Children(FileTree.Root).First;
            bool Inside(int index)
            {
                while (index > folder)
                    index = tree.Parent(index);
                return index == folder;
            }

            var all = Enumerable.Range(1, tree.Count - 1).Where(i => ShouldMatch(tree, i, filter)).ToArray();
            var inside = all.Where(i => i != folder && Inside(i)).ToArray();
            var files = inside.Where(i => !tree.IsFolder(i)).ToArray();
            var counted = files.Where(i => !tree.Has(i, EntryFlags.HardLinkCopy)).ToArray();

            Assert.All(Enumerable.Range(1, tree.Count - 1), i => Assert.Equal(all.Contains(i), TreeQueries.Matches(tree, i, filter)));
            var found = TreeQueries.Search(tree, filter, SortBy.Size, true, CancellationToken.None, folder);
            Assert.Equal(inside, found.Order());
            Assert.Equal(inside.Select(tree.Size).OrderDescending(), found.Select(tree.Size));
            Assert.Equal(files.Select(tree.Size).OrderDescending().Take(7), TreeQueries.Largest(tree, 7, filter, folder).Select(tree.Size));
            Assert.All(TreeQueries.Largest(tree, 7, filter, folder), i => Assert.Contains(i, files));

            IReadOnlyList<BreakdownRow>[] breakdowns =
            [
                TreeQueries.ByCategory(tree, filter, folder), TreeQueries.ByExtension(tree, filter, folder),
                TreeQueries.ByAge(tree, filter, Now, folder), TreeQueries.BySize(tree, filter, folder),
            ];
            Assert.All(breakdowns, rows => Assert.Equal(
                (files.Length, counted.Sum(tree.Size), counted.Sum(tree.Allocated)),
                (rows.Sum(r => r.Files), rows.Sum(r => r.Size), rows.Sum(r => r.Allocated))));

            var sizes = TreeQueries.FilteredSizes(tree, filter, cancel: TestContext.Current.CancellationToken);
            var allFiles = all.Where(i => !tree.IsFolder(i)).ToHashSet();
            Assert.All(Enumerable.Range(0, tree.Count), i => Assert.Equal(
                tree.IsFolder(i)
                    ? tree.Descendants(i).Where(f => allFiles.Contains(f) && !tree.Has(f, EntryFlags.HardLinkCopy)).Sum(tree.Size)
                    : allFiles.Contains(i) ? tree.Size(i) : 0,
                sizes[i]));
        }
    }

    [Fact]
    public void Text_finds_parts_of_names_and_wildcards_match_whole_names()
    {
        var tree = Flat(File("Report.PDF", 1), File("my report.txt", 1), File("a1.log", 1), File(@"odd\name", 1), File("[x]", 1));

        Assert.Equal(["my report.txt", "Report.PDF"], Search(tree, new() { Text = "rePORT" }));
        Assert.Equal(["Report.PDF"], Search(tree, new() { Text = "report*" }));
        Assert.Equal(["a1.log"], Search(tree, new() { Text = "a?.log" }));
        Assert.Equal([@"odd\name"], Search(tree, new() { Text = @"*d\n*" }));
        Assert.Equal(["[x]"], Search(tree, new() { Text = "[x]" }));
        Assert.Empty(Search(tree, new() { Text = "port?" }));
        Assert.Equal(5, Search(tree, new() { Text = "" }).Length);
    }

    [Theory]
    [InlineData(200_000)]
    [InlineData(200_001)]
    public void Small_and_huge_results_are_sorted_by_name(int count)
    {
        var tree = new FileTree("/");
        // 7 shares no factor with the count, so every number shows up once, far from its sorted place
        tree.AddChildren(FileTree.Root, [.. Enumerable.Range(0, count).Select(i =>
            new NewEntry($"{(i % 2 == 0 ? 'f' : 'F')}ile {i * 7L % count:D6}", 0, 0, 0, EntryFlags.None))]);
        tree.Complete();

        var names = TreeQueries.Search(tree, EntryFilter.Everything, SortBy.Name, false, TestContext.Current.CancellationToken)
            .Select(tree.Name);

        Assert.Equal(Enumerable.Range(0, count).Select(i => $"FILE {i:D6}"), names.Select(name => name.ToUpperInvariant()));
    }

    [Fact]
    public void Equal_names_in_a_huge_result_keep_their_order()
    {
        var tree = new FileTree("/");
        tree.AddChildren(FileTree.Root, [.. Enumerable.Range(0, 200_001).Select(i =>
            new NewEntry(i % 3 == 0 ? "b" : "a", 0, 0, 0, EntryFlags.None))]);
        tree.Complete();

        var found = TreeQueries.Search(tree, EntryFilter.Everything, SortBy.Name, false, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(1, 200_001).OrderBy(tree.Name, StringComparer.Ordinal), found);
    }

    [Fact]
    public void Search_sorts_by_every_column()
    {
        var tree = Flat(File("b", 3, modified: Now), File("C", 1, modified: Now.AddDays(-1)), File("a", 2));

        string[] Sorted(SortBy sort, bool descending) =>
            Names(tree, TreeQueries.Search(tree, EntryFilter.Everything, sort, descending, default));
        Assert.Equal(["a", "b", "C"], Sorted(SortBy.Name, false));
        Assert.Equal(["b", "a", "C"], Sorted(SortBy.Size, true));
        Assert.Equal(["b", "C", "a"], Sorted(SortBy.Modified, true));
        Assert.Throws<OperationCanceledException>(() =>
            TreeQueries.Search(tree, EntryFilter.Everything, SortBy.Name, false, new CancellationToken(true)));
    }

    [Fact]
    public void Children_come_biggest_first_without_removed_ones()
    {
        var tree = Flat(new("small", 1, 900, 0, 0), new("big", 5, 6, 0, 0), new("gone", 9, 9, 0, 0), new("mid", 3, 4, 0, 0));
        tree.Remove(3);

        Assert.Equal(["big", "mid", "small"], Names(tree, TreeQueries.ChildrenBySize(tree, FileTree.Root)));
        Assert.Equal(["small", "big", "mid"], Names(tree, TreeQueries.ChildrenBySize(tree, FileTree.Root, onDisk: true)));
        Assert.Empty(TreeQueries.ChildrenBySize(tree, 1));
        Assert.Empty(TreeQueries.Largest(tree, 0, EntryFilter.Everything));
    }

    [Theory]
    [InlineData("photo.JPG", FileCategory.Pictures)]
    [InlineData("movie.mkv", FileCategory.Videos)]
    [InlineData("song.flac", FileCategory.Audio)]
    [InlineData("thesis.docx", FileCategory.Documents)]
    [InlineData("backup.tar.gz", FileCategory.Archives)]
    [InlineData("game.apk", FileCategory.Apps)]
    [InlineData("main.cs", FileCategory.Code)]
    [InlineData("pagefile.sys", FileCategory.System)]
    [InlineData(".zip", FileCategory.Other)]
    [InlineData("zip", FileCategory.Other)]
    [InlineData("zip.", FileCategory.Other)]
    [InlineData("", FileCategory.Other)]
    public void Categories_follow_the_extension(string name, FileCategory expected) =>
        Assert.Equal(expected, TreeQueries.CategoryOf(name));

    [Fact]
    public void Breakdowns_group_files_with_plain_labels()
    {
        const long mb = 1 << 20;
        var tree = Flat(
            File("a.jpg", 1024 * mb, modified: Now.AddDays(-1)),
            File("b.JPG", 1024 * mb - 1, modified: Now.AddDays(-31)),
            File(".nomedia", 0, modified: Now.AddDays(5)),
            File("c.txt", mb, modified: Now.AddYears(-1).AddDays(-1)),
            File("1. notes and more", 1, modified: Now.AddYears(-3)),
            File("d.txt", 1));

        Assert.Equal(
            [new("Pictures", 2, 2048 * mb - 1, 2048 * mb + 1), new("Documents", 2, mb + 1, mb + 3), new("Other", 2, 1, 3)],
            TreeQueries.ByCategory(tree, EntryFilter.Everything));
        Assert.Equal(
            [(".jpg", 2L), (".txt", 2L), ("No extension", 2L)],
            TreeQueries.ByExtension(tree, EntryFilter.Everything).Select(r => (r.Label, r.Files)));
        Assert.Equal(
            [("Last 30 days", 2L), ("30 days to 6 months", 1L), ("6 to 12 months", 0L), ("1 to 2 years", 1L),
                ("Older than 2 years", 1L), ("Unknown date", 1L)],
            TreeQueries.ByAge(tree, EntryFilter.Everything, Now).Select(r => (r.Label, r.Files)));
        Assert.Equal(
            [("1 GB or more", 1L), ("100 MB to 1 GB", 1L), ("10 MB to 100 MB", 0L), ("1 MB to 10 MB", 1L),
                ("Under 1 MB", 2L), ("Empty", 1L), ("Unknown size", 0L)],
            TreeQueries.BySize(tree, EntryFilter.Everything).Select(r => (r.Label, r.Files)));
    }

    [Theory]
    [InlineData("photo.JPG", ".JPG")]
    [InlineData("archive.tar.gz", ".gz")]
    [InlineData(".nomedia", "")]
    [InlineData("ends in a dot.", "")]
    [InlineData("1. notes and more", "")]
    [InlineData("README", "")]
    public void Files_are_grouped_by_the_extension_of_their_name(string name, string extension)
    {
        Assert.Equal(extension, TreeQueries.ExtensionOf(name));
        var group = Assert.Single(TreeQueries.ByExtension(Flat(File(name, 5)), EntryFilter.Everything));
        Assert.Equal(extension == "" ? "No extension" : extension.ToLowerInvariant(), group.Label);
    }

    [Fact]
    public void A_file_without_details_is_never_called_empty_or_small()
    {
        // this is what a lister reports when it can't read the details
        var tree = Flat(new("unknown", 0, 0, 0, 0), File("empty", 0, modified: Now), File("small", 5), new("folder", 0, 0, 0, EntryFlags.Folder));

        Assert.Equal([true, false, false, false], Enumerable.Range(1, 4).Select(tree.HasUnknownSize));
        Assert.Equal(
            [("Under 1 MB", 1L), ("Empty", 1L), ("Unknown size", 1L)],
            TreeQueries.BySize(tree, EntryFilter.Everything).TakeLast(3).Select(r => (r.Label, r.Files)));
        Assert.Equal(["empty", "folder", "small"], Search(tree, new() { MaxSize = 100 }));
        Assert.Equal(["empty", "folder", "small"], Search(tree, new() { MinSize = 0 }));
        Assert.Equal(["empty", "folder", "small", "unknown"], Search(tree, EntryFilter.Everything));
    }

    [Fact]
    public void Attribute_rows_are_what_excluding_the_flag_removes()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var tree = RandomTree(seed);
            // also ask inside a hidden folder, where everything counts as hidden
            foreach (var folder in tree.Descendants(FileTree.Root).Where(tree.IsFolder).Prepend(FileTree.Root))
            {
                (long, long, long) Total(EntryFilter filter)
                {
                    var rows = TreeQueries.BySize(tree, filter, folder);
                    return (rows.Sum(r => r.Files), rows.Sum(r => r.Size), rows.Sum(r => r.Allocated));
                }

                var all = Total(EntryFilter.Everything);
                foreach (var row in TreeQueries.ByAttribute(tree, folder).Take(3))
                {
                    var left = Total(new EntryFilter { Exclude = Enum.Parse<EntryFlags>(row.Label) });
                    Assert.Equal((all.Item1 - left.Item1, all.Item2 - left.Item2, all.Item3 - left.Item3), (row.Files, row.Size, row.Allocated));
                }
            }
        }
    }

    [Fact]
    public void Attributes_can_overlap_and_count_links()
    {
        var tree = Flat(
            File("h", 1, EntryFlags.Hidden),
            File("p", 10, EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected),
            File("c", 100, EntryFlags.CloudOnly),
            Folder("junction", EntryFlags.Link | EntryFlags.Hidden),
            File("link", 0, EntryFlags.Link),
            Folder("folder", EntryFlags.CloudOnly),
            File("plain", 1000));

        Assert.Equal(
            [("Hidden", 2L, 11L), ("System", 1L, 10L), ("Protected", 1L, 10L), ("Cloud only", 1L, 100L), ("Links", 2L, 0L)],
            TreeQueries.ByAttribute(tree).Select(r => (r.Label, r.Files, r.Size)));
    }
}
