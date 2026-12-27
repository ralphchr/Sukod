using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Sukod.Core;

namespace Sukod.Tests;

public class DeletionRulesTests
{
    private static readonly ProtectedPaths Windows = new(
        [@"C:\Windows", @"C:\Users\Public\Core"], [@"C:\bootmgr", @"C:\pagefile.sys"]);

    /// <summary>A tree with one path in it. Every part but the last is a folder.</summary>
    private static (FileTree Tree, int Index) Tree(string root, string path, EntryFlags last = EntryFlags.None)
    {
        var tree = new FileTree(root);
        var index = FileTree.Root;
        var parts = path.Split(tree.Separator);
        for (var i = 0; i < parts.Length; i++)
            index = tree.AddChildren(index, [new NewEntry(parts[i], 0, 0, 0, i < parts.Length - 1 ? EntryFlags.Folder : last)]);
        tree.Complete();
        return (tree, index);
    }

    private static DeletionBlock Check(string root, string path, ProtectedPaths rules, EntryFlags last = EntryFlags.None)
    {
        var (tree, index) = Tree(root, path, last);
        return Deletion.Check(tree, index, rules);
    }

    [Theory]
    [InlineData(@"C:\", "Windows", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", @"windows\SYSTEM32\file.dll", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", "Windows2", DeletionBlock.None)]
    [InlineData(@"C:\", "Window", DeletionBlock.None)]
    [InlineData(@"C:\", @"data\Windows", DeletionBlock.None)]
    [InlineData(@"D:\", "Windows", DeletionBlock.None)]
    [InlineData(@"C:\", "Users", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", @"Users\Public\Core2", DeletionBlock.None)]
    [InlineData(@"C:\", @"Users\Public\Other", DeletionBlock.None)]
    [InlineData(@"C:\Windows\Temp", "file", DeletionBlock.SystemFolder)]
    [InlineData(@"\\?\C:\", "Windows", DeletionBlock.SystemFolder)]
    [InlineData(@"\\.\C:\", "Windows", DeletionBlock.SystemFolder)]
    [InlineData("C:/", "Windows", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\data\..", "Windows", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\..\.\", "Windows", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", "Windows.", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", "Windows. .", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\Windows \", "file", DeletionBlock.SystemFolder)]
    [InlineData(@"C:\", "BOOTMGR", DeletionBlock.BootFile)]
    [InlineData(@"C:\", "bootmgr2", DeletionBlock.None)]
    [InlineData(@"C:\", "pagefile.sys", DeletionBlock.MemoryFile)]
    [InlineData(@"D:\", "Pagefile.sys", DeletionBlock.MemoryFile)]
    [InlineData(@"D:\", "hiberfil.sys", DeletionBlock.MemoryFile)]
    [InlineData(@"D:\", "swapfile.sys", DeletionBlock.MemoryFile)]
    [InlineData(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\", "swapfile.sys", DeletionBlock.MemoryFile)]
    [InlineData(@"\\server\share\", "file", DeletionBlock.NetworkPath)]
    [InlineData(@"\\localhost\C$\", "Windows", DeletionBlock.NetworkPath)]
    [InlineData(@"\\?\UNC\localhost\C$\", "data", DeletionBlock.NetworkPath)]
    [InlineData(@"D:\", @"copies\pagefile.sys", DeletionBlock.None)]
    public void Windows_paths_are_compared_by_folder(string root, string path, DeletionBlock expected) =>
        Assert.Equal(expected, Check(root, path, Windows, path is "Users" or "Windows" ? EntryFlags.Folder : EntryFlags.None));

    [Theory]
    [InlineData("/", "system", DeletionBlock.SystemFolder)]
    [InlineData("/", "system/app/x.apk", DeletionBlock.SystemFolder)]
    [InlineData("/", "system2", DeletionBlock.None)]
    [InlineData("/", "storage", DeletionBlock.SystemFolder)]
    [InlineData("/storage/emulated/0", "android/data/x", DeletionBlock.SystemFolder)]
    [InlineData("/storage/emulated/0", "Android2", DeletionBlock.None)]
    [InlineData("/storage/emulated/0", "pagefile.sys", DeletionBlock.None)]
    [InlineData("/storage/emulated/0", @"odd\..\Android", DeletionBlock.None)]
    public void Android_paths_are_compared_by_folder(string root, string path, DeletionBlock expected) =>
        Assert.Equal(expected, Check(root, path, new(["/system", "/storage/emulated/0/Android"], []), EntryFlags.Folder));

    [Theory]
    [InlineData(@"X:\", @"program files\App\x.dll", true)]
    [InlineData(@"X:\", @"Program Files 2\App\x.dll", false)]
    [InlineData(@"X:\", @"Users\bob\APPDATA\Local\App\x.dll", true)]
    [InlineData(@"X:\", @"Users\bob\AppData\x.dll", true)]
    [InlineData(@"X:\", @"Users\bob\AppData2\x.dll", false)]
    [InlineData(@"X:\", @"Users\bob\Documents\AppData\x.dll", false)]
    [InlineData(@"X:\", @"Users\AppData\x.dll", false)]
    [InlineData(@"X:\", @"Users\x.dll", false)]
    [InlineData(@"X:\Users\bob", @"AppData\x.dll", true)]
    [InlineData(@"\\?\X:\Users\bob\AppData\Roaming", "x.dll", true)]
    [InlineData(@"Y:\", @"Program Files\App\x.dll", false)]
    [InlineData("/", "Program Files/x", false)]
    public void Files_of_programs_are_recognised_but_can_be_deleted(string root, string path, bool expected)
    {
        var rules = new ProtectedPaths([], []) { ProgramFolders = [@"X:\Program Files", @"X:\Users\*\AppData"] };
        var (tree, index) = Tree(root, path);

        Assert.Equal(expected, Deletion.ProgramChecker(tree, rules)(index));
        Assert.Equal(DeletionBlock.None, Deletion.Check(tree, index, rules));
    }

    [Fact]
    public void Files_of_programs_are_recognised_when_the_user_folders_are_moved()
    {
        using var folder = new TestFolder();
        folder.File(@"other drive\People\bob\AppData\x.dll", 1);
        folder.Junction("People", Path.Join(folder.Path, @"other drive\People"));
        var rules = new ProtectedPaths([], []) { ProgramFolders = [Path.Join(folder.Path, @"People\*\AppData")] };

        foreach (var root in new[] { Path.Join(folder.Path, @"other drive\People"), Path.Join(folder.Path, "People") })
        {
            var (tree, index) = Tree(root, @"bob\AppData\x.dll");
            Assert.True(Deletion.ProgramChecker(tree, rules)(index));
            (tree, index) = Tree(root, @"bob\Documents\x.dll");
            Assert.False(Deletion.ProgramChecker(tree, rules)(index));
        }
    }

    [Fact]
    public void One_checker_for_many_entries_says_the_same_also_after_something_was_removed()
    {
        var tree = new FileTree(@"C:\");
        var first = tree.AddChildren(FileTree.Root,
            [new("Windows", 0, 0, 0, EntryFlags.Folder), new("mixed", 0, 0, 0, EntryFlags.Folder), new("pagefile.sys", 1, 1, 0, 0), new("Users", 0, 0, 0, EntryFlags.Folder)]);
        tree.AddChildren(first, [new("a.dll", 1, 1, 0, 0)]);
        var inside = tree.AddChildren(first + 1, [new("phone", 1, 1, 0, EntryFlags.ViewOnly), new("closed", 0, 0, 0, EntryFlags.Folder | EntryFlags.Unreadable), new("free", 1, 1, 0, 0)]);
        tree.AddChildren(first + 3, [new("bob", 1, 1, 0, 0)]);
        tree.Complete();
        var check = Deletion.Checker(tree, Windows);
        var seen = new List<DeletionBlock>();

        CheckAll();
        tree.Remove(inside);
        CheckAll();
        tree.Remove(inside + 1);
        CheckAll();

        // the folder can go once nothing in it is in the way any more
        Assert.Equal([DeletionBlock.ViewOnly, DeletionBlock.UnknownContent, DeletionBlock.None], seen);

        void CheckAll()
        {
            for (var i = 0; i < tree.Count; i++)
                Assert.Equal(Deletion.Check(tree, i, Windows), check(i));
            seen.Add(check(first + 1));
        }
    }

    [Fact]
    public void The_scanned_folder_itself_stays() =>
        Assert.Equal(DeletionBlock.ScanRoot, Deletion.Check(Tree(@"D:\", "a").Tree, FileTree.Root, Windows));

    [Theory]
    [InlineData(EntryFlags.ViewOnly, DeletionBlock.ViewOnly)]
    [InlineData(EntryFlags.Folder | EntryFlags.Unreadable, DeletionBlock.UnknownContent)]
    public void One_blocked_entry_blocks_every_folder_around_it(EntryFlags flags, DeletionBlock expected)
    {
        var (tree, index) = Tree(@"D:\", @"a\b\c", flags);

        Assert.Equal(expected, Deletion.Check(tree, index, Windows));
        Assert.Equal(expected, Deletion.Check(tree, tree.Parent(index), Windows));
        Assert.Equal(expected, Deletion.Check(tree, tree.Parent(tree.Parent(index)), Windows));
        Assert.Equal(DeletionBlock.None, Check(@"D:\", @"a\b\c", Windows, EntryFlags.Folder));
    }

    [Fact]
    public void A_scan_through_a_link_is_still_protected()
    {
        using var folder = new TestFolder();
        folder.File(@"real\inner\protected\file", 1);
        folder.Junction("link1", Path.Join(folder.Path, "real"));
        var link = folder.Junction("link2", Path.Join(folder.Path, "link1"));
        var rules = new ProtectedPaths([Path.Join(folder.Path, @"real\inner\protected")], []);

        Assert.Equal(DeletionBlock.SystemFolder, Check(link, @"inner\protected\file", rules));
        Assert.Equal(DeletionBlock.SystemFolder, Check(Path.Join(link, "inner"), "protected", rules, EntryFlags.Folder));
        Assert.Equal(DeletionBlock.None, Check(link, @"inner\protected2\file", rules));
    }

    [Fact]
    public void A_scan_through_a_short_name_is_still_protected()
    {
        using var folder = new TestFolder();
        var real = folder.Folder("a rather long name");
        folder.Folder(@"a rather long name\protected");
        var name = new StringBuilder(1000);
        Assert.NotEqual(0u, GetShortPathNameW(real, name, (uint)name.Capacity));
        if (!name.ToString().Contains('~') || Path.GetFileName(name.ToString()) == Path.GetFileName(real))
            Assert.Skip("This drive has no short names.");

        var rules = new ProtectedPaths([Path.Join(real, "protected")], []);
        Assert.Equal(DeletionBlock.SystemFolder, Check(name.ToString(), "protected", rules, EntryFlags.Folder));
    }

    [Fact]
    public void A_scan_through_a_subst_drive_is_still_protected()
    {
        using var folder = new TestFolder();
        folder.File(@"real\protected\file", 1);
        folder.File(@"real\free\file", 1);
        var letter = Enumerable.Range('F', 20).Select(c => (char)c).Last(c => !Directory.Exists($@"{c}:\") && !Drives().Contains(c));
        Run("subst.exe", $"{letter}:", Path.Join(folder.Path, "real"));
        try
        {
            Assert.True(File.Exists($@"{letter}:\protected\file"));
            var rules = new ProtectedPaths([Path.Join(folder.Path, @"real\protected")], []);
            Assert.Equal(DeletionBlock.SystemFolder, Check($@"{letter}:\", "protected", rules, EntryFlags.Folder));
            Assert.Equal(DeletionBlock.SystemFolder, Check($@"{letter}:\protected", "file", rules));
            Assert.Equal(DeletionBlock.None, Check($@"{letter}:\", "free", rules, EntryFlags.Folder));

            // and the other way around, when the rule itself uses the drive
            rules = new([$@"{letter}:\protected"], []);
            Assert.Equal(DeletionBlock.SystemFolder, Check(Path.Join(folder.Path, "real"), "protected", rules, EntryFlags.Folder));
        }
        finally
        {
            Run("subst.exe", $"{letter}:", "/D");
        }

        static IEnumerable<char> Drives() => DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0]));
    }

    [Fact]
    public void Nothing_is_deleted_when_the_real_path_is_unknown()
    {
        using var folder = new TestFolder();
        var locked = folder.Folder("locked");
        folder.File(@"locked\file", 1);
        Assert.Equal(DeletionBlock.None, Check(locked, "file", Windows));

        // without the right to synchronize, the folder is visible but can't be opened
        Run("icacls.exe", locked, "/deny", "*S-1-1-0:(S)");
        try
        {
            Assert.Equal(DeletionBlock.UnknownContent, Check(locked, "file", Windows));
        }
        finally
        {
            Run("icacls.exe", locked, "/remove:d", "*S-1-1-0");
        }
    }

    [Theory]
    [InlineData("Windows")]
    [InlineData("C:Windows")]
    [InlineData("C:")]
    [InlineData(@"\Windows")]
    [InlineData(@"\\?\C:Windows")]
    [InlineData(@"\\?\GLOBALROOT\Device")]
    public void Roots_that_depend_on_the_current_folder_are_refused(string root) =>
        Assert.Equal(DeletionBlock.UnknownContent, Check(root, "file", new([], [])));

    [Theory]
    [InlineData("photo.jpg::$DATA")]
    [InlineData("photo.jpg:stream")]
    [InlineData(@"..\photo.jpg")]
    [InlineData("../photo.jpg")]
    public void Names_that_mean_something_else_to_Windows_are_refused(string name)
    {
        var tree = new FileTree(@"D:\");
        var folder = tree.AddChildren(FileTree.Root, [new("folder", 0, 0, 0, EntryFlags.Folder), new(name, 0, 0, 0, EntryFlags.Folder)]);
        tree.AddChildren(folder, [new(name, 1, 1, 0, 0)]);
        var inside = tree.AddChildren(folder + 1, [new("file", 1, 1, 0, 0)]);
        tree.Complete();

        Assert.All([folder, folder + 1, folder + 2, inside], i =>
            Assert.Equal(DeletionBlock.UnknownContent, Deletion.Check(tree, i, Windows)));
    }

    private static void Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments)
        {
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder name, uint size);
}
