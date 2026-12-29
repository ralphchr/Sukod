using Sukod.Core;

namespace Sukod.Tests;

public class FileTreeTests
{
    private static NewEntry File(string name, long size, EntryFlags flags = EntryFlags.None) =>
        new(name, size, size * 2, 100, flags);

    private static NewEntry Folder(string name) => new(name, 0, 0, 0, EntryFlags.Folder);

    [Fact]
    public void Totals_include_hidden_files_and_count_hard_links_once()
    {
        var tree = new FileTree(@"X:\");
        var first = tree.AddChildren(FileTree.Root, [Folder("a"), File("top", 1, EntryFlags.Hidden)]);
        var inside = tree.AddChildren(first, [Folder("b"), File("one", 10, EntryFlags.Hidden | EntryFlags.System)]);
        tree.AddChildren(inside, [File("two", 100), File("again", 100, EntryFlags.HardLinkCopy)]);
        tree.Complete();

        Assert.Equal(111, tree.Size(FileTree.Root));
        Assert.Equal(222, tree.Allocated(FileTree.Root));
        Assert.Equal(4, tree.FileCount(FileTree.Root));
        Assert.Equal(2, tree.FolderCount(FileTree.Root));
        Assert.Equal(110, tree.Size(first));
        Assert.Equal(@"X:\a\b\two", tree.FullPath(inside + 2));
    }

    [Fact]
    public void Names_survive_even_when_they_are_invalid_text()
    {
        string[] names = [".nomedia", "Ñandú é", "日本語 📁", "broken \uD800 name", new string('ж', 255)];
        var tree = new FileTree("/sdcard");
        var first = tree.AddChildren(FileTree.Root, names.Select(n => File(n, 1)).ToArray());

        Assert.Equal(names, names.Select((_, i) => tree.Name(first + i)));
        Assert.Equal("/sdcard/.nomedia", tree.FullPath(first));
        Assert.False(tree.Has(first + 2, EntryFlags.Folder));
        Assert.Equal(EntryFlags.None, tree.Flags(first + 2));
    }

    [Fact]
    public void Removing_a_folder_updates_every_parent()
    {
        var tree = new FileTree("/r");
        var a = tree.AddChildren(FileTree.Root, [Folder("a"), File("keep", 5)]);
        var b = tree.AddChildren(a, [Folder("b")]);
        var file = tree.AddChildren(b, [File("x", 7)]);
        tree.Complete();

        tree.Remove(b);
        tree.Remove(b);

        Assert.Equal(5, tree.Size(FileTree.Root));
        Assert.Equal(1, tree.FileCount(FileTree.Root));
        Assert.Equal(1, tree.FolderCount(FileTree.Root));
        Assert.True(tree.Has(file, EntryFlags.Removed));
        Assert.DoesNotContain(file, tree.Descendants(FileTree.Root));
    }

    [Fact]
    public void Details_can_be_corrected_only_before_the_totals()
    {
        var tree = new FileTree(@"X:\");
        var folder = tree.AddChildren(FileTree.Root, [new NewEntry("folder", 0, 0, 0, EntryFlags.Folder)]);
        var file = tree.AddChildren(folder, [new NewEntry("file", 10, 20, 1000, 0)]);

        tree.SetDetails(file, 300, 400, 2000);
        Assert.Throws<ArgumentException>(() => tree.SetDetails(folder, 1, 1, 1));
        tree.Complete();

        Assert.Equal((300, 400), (tree.Size(FileTree.Root), tree.Allocated(FileTree.Root)));
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(2000), tree.Modified(file));
        Assert.Throws<InvalidOperationException>(() => tree.SetDetails(file, 1, 1, 1));
        Assert.Equal(300, tree.Size(file));
    }

    [Fact]
    public void Entries_removed_before_adding_up_are_not_counted()
    {
        var tree = new FileTree("/r");
        var a = tree.AddChildren(FileTree.Root, [Folder("a"), File("gone", 5, EntryFlags.Removed), File("keep", 2)]);
        tree.AddChildren(a, [File("inside", 7)]);
        tree.Complete();

        Assert.Equal(9, tree.Size(FileTree.Root));
        Assert.Equal(2, tree.FileCount(FileTree.Root));
    }

    [Theory]
    [InlineData("/data/odd\\name", "/data/odd\\name/x")]
    [InlineData("X:\\", "X:\\x")]
    [InlineData("\\\\?\\X:\\long", "\\\\?\\X:\\long\\x")]
    public void Paths_use_the_separator_of_the_root(string root, string expected)
    {
        var tree = new FileTree(root);
        Assert.Equal(expected, tree.FullPath(tree.AddChildren(FileTree.Root, [File("x", 1)])));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/data")]
    [InlineData(@"C:\")]
    public void Entries_are_found_by_their_path(string root)
    {
        var tree = new FileTree(root);
        var folder = tree.AddChildren(FileTree.Root, [new("日本", 0, 0, 0, EntryFlags.Folder), new("base", 1, 1, 1, EntryFlags.None), new("Base", 1, 1, 1, EntryFlags.None)]);
        tree.AddChildren(folder, [new("abcd", 1, 1, 1, EntryFlags.None), new("ab", 1, 1, 1, EntryFlags.None), new("ж", 1, 1, 1, EntryFlags.None)]);
        tree.Complete();

        Assert.Equal(Enumerable.Range(0, tree.Count).Select(index => (int?)index), Enumerable.Range(0, tree.Count).Select(index => tree.Find(tree.FullPath(index))));
        // the last one starts like the root but lies beside it
        foreach (var path in new[] { "elsewhere", tree.FullPath(folder) + "x", tree.FullPath(folder + 1) + tree.Separator + "ab", "/database" })
            Assert.Null(tree.Find(path));
    }

    [Fact]
    public void Everything_around_an_unknown_size_is_incomplete()
    {
        var some = 0;
        for (var seed = 0; seed < 20; seed++)
        {
            // has deleted entries and files without a date
            var tree = TreeQueriesTests.RandomTree(seed);
            var random = new Random(seed);
            for (var i = 0; i < 4; i++)
                tree.AddFlags(random.Next(tree.Count), EntryFlags.Unreadable);
            bool IsKnown(int index) => !tree.Has(index, EntryFlags.Unreadable) && !tree.HasUnknownSize(index);

            var incomplete = tree.FindIncomplete();

            Assert.Equal(tree.Count, incomplete.Count);
            for (var i = 0; i < tree.Count; i++)
            {
                var expected = !tree.Has(i, EntryFlags.Removed) && !(IsKnown(i) && tree.Descendants(i).All(IsKnown));
                Assert.True(expected == incomplete[i], $"seed {seed}: {tree.FullPath(i)}");
                some += incomplete[i] ? 1 : 0;
            }
        }

        Assert.InRange(some, 100, 5000);

        var unknown = new FileTree("/r");
        var folder = unknown.AddChildren(FileTree.Root, [Folder("a"), Folder("b"), File("empty", 0)]);
        unknown.AddChildren(folder, [new("no details", 0, 0, 0, 0)]);
        unknown.Complete();
        Assert.Equal([true, true, false, false, true], unknown.FindIncomplete().Cast<bool>());
        // what is gone can't make anything uncertain
        unknown.Remove(folder);
        Assert.False(unknown.FindIncomplete().HasAnySet());
    }

    [Theory]
    [InlineData(1601, 1)]
    [InlineData(1969, 1)]
    [InlineData(1970, 1)]
    [InlineData(1971, 365 * 24 * 60 * 60)]
    [InlineData(9999, uint.MaxValue)]
    public void Every_date_that_could_be_read_stays_known(int year, uint seconds) =>
        Assert.Equal(seconds, FileTree.ToSeconds(new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void Entries_and_names_can_fill_more_than_one_block()
    {
        const int count = 70_000;
        var tree = new FileTree("/r");
        string NameOf(int i) => i % 2 == 0 ? $"{i}-{new string('a', i % 90)}" : $"{i}-{new string('ж', i % 90)}";
        var first = tree.AddChildren(FileTree.Root, Enumerable.Range(0, count).Select(i => File(NameOf(i), i)).ToArray());
        tree.Complete();

        for (var i = 0; i < count; i++)
            Assert.Equal(NameOf(i), tree.Name(first + i));
        Assert.Equal((long)count * (count - 1) / 2, tree.Size(FileTree.Root));
    }

    [Fact]
    public void Many_threads_can_add_folders_at_once()
    {
        const int folders = 300, files = 400;
        var tree = new FileTree("/r");
        var first = tree.AddChildren(FileTree.Root, Enumerable.Range(0, folders).Select(i => Folder($"f{i}")).ToArray());
        Parallel.For(0, folders, i =>
            tree.AddChildren(first + i, Enumerable.Range(0, files).Select(n => File($"{i}-{n}", n)).ToArray()));
        tree.Complete();

        Assert.Equal(1 + folders + folders * files, tree.Count);
        Assert.Equal((long)folders * files * (files - 1) / 2, tree.Size(FileTree.Root));
        for (var i = 0; i < folders; i++)
            Assert.Equal($"{i}-7", tree.Name(tree.Children(first + i).First + 7));
    }
}
