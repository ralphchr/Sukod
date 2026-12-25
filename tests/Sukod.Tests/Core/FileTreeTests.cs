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
