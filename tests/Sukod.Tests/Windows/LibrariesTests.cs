using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests.Windows;

public class LibrariesTests
{
    private static readonly byte[] First = [.. Enumerable.Range(0, 100_000).Select(i => (byte)i)], Second = [1, 2, 3];

    private static MemoryStream Packed()
    {
        var packed = new MemoryStream();
        using (var archive = new ZipArchive(packed, ZipArchiveMode.Create, true))
        {
            foreach (var (name, content) in (ReadOnlySpan<(string, byte[])>)[("first.dll", First), ("second.dll", Second)])
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        return packed;
    }

    /// <summary>Unpacks and closes the files again. Returns their folder.</summary>
    private static string Unpack(string root, bool isPrivileged)
    {
        using var packed = Packed();
        var files = Libraries.Unpack(packed, root, "1.2.3", isPrivileged);
        files.ForEach(file => file.Dispose());
        var folder = Path.Join(root, "Sukod", "1.2.3");
        Assert.Equal([Path.Join(folder, "first.dll"), Path.Join(folder, "second.dll")], files.Select(file => file.Name));
        Assert.Equal(["first.dll", "second.dll"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
        Assert.Equal(First, File.ReadAllBytes(files[0].Name));
        Assert.Equal(Second, File.ReadAllBytes(files[1].Name));
        return folder;
    }

    [Fact]
    public void Files_are_used_again_and_only_changed_ones_are_replaced()
    {
        using var root = new TestFolder();
        var folder = Unpack(root.Path, false);
        var kept = File.GetCreationTimeUtc(folder + @"\first.dll");
        var changed = Second.ToArray();
        changed[1]++;
        File.WriteAllBytes(folder + @"\second.dll", changed);

        Unpack(root.Path, false);
        Assert.Equal(kept, File.GetCreationTimeUtc(folder + @"\first.dll"));

        File.WriteAllBytes(folder + @"\first.dll", [.. First, 0]);
        Unpack(root.Path, false);
    }

    [Fact]
    public void Nobody_can_change_a_file_between_the_check_and_the_load()
    {
        using var root = new TestFolder();
        using var packed = Packed();
        var files = Libraries.Unpack(packed, root.Path, "1.2.3", false);

        Assert.Throws<IOException>(() => File.WriteAllBytes(files[0].Name, First));
        Assert.Throws<IOException>(() => File.Delete(files[0].Name));
        Assert.Throws<IOException>(() => Directory.Move(Path.Join(root.Path, "Sukod"), Path.Join(root.Path, "away")));

        // Sukod is started again while the first one still has them open
        Unpack(root.Path, false);
        files.ForEach(file => file.Dispose());
    }

    [Fact]
    public void A_file_that_is_held_for_good_is_named()
    {
        using var root = new TestFolder();
        var path = Path.Join(Unpack(root.Path, false), "second.dll");
        File.WriteAllBytes(path, First);
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var error = Assert.Throws<IOException>(() => Unpack(root.Path, false));
        Assert.StartsWith($"{path} can't be replaced. ", error.Message);
    }

    [Fact]
    public void A_held_file_is_tried_again_no_matter_how_long_it_takes_to_write_the_new_one()
    {
        using var root = new TestFolder();
        var folder = Unpack(root.Path, false);
        File.WriteAllBytes(folder + @"\second.dll", First);
        using var held = new FileStream(folder + @"\second.dll", FileMode.Open, FileAccess.Read, FileShare.Read);
        var isSlow = true;
        using var packed = new Watched(() =>
        {
            var unfinished = new DirectoryInfo(folder).GetFiles().SingleOrDefault(file => file.Extension != ".dll");
            if (unfinished is { Length: > 0 })
                held.Dispose(); // it is written completely, so the first attempt to replace the held file has failed
            else if (unfinished is not null && isSlow)
            {
                Thread.Sleep(1100);
                isSlow = false;
            }
        });

        Libraries.Unpack(packed, root.Path, "1.2.3", false).ForEach(file => file.Dispose());
        Assert.False(held.CanRead);
        Unpack(root.Path, false);
    }

    [Fact]
    public void No_file_stays_open_when_the_packed_copy_cannot_be_read()
    {
        using var root = new TestFolder();
        var path = Path.Join(Unpack(root.Path, false), "first.dll");
        using var packed = new Watched(CheckClosed);

        Assert.Throws<IOException>(() => Libraries.Unpack(packed, root.Path, "1.2.3", false));
        CheckClosed();

        // throws while anything has the file open
        void CheckClosed() => File.OpenWrite(path).Dispose();
    }

    [Fact]
    public void Starts_at_the_same_moment_all_get_the_files()
    {
        using var root = new TestFolder();
        Parallel.For(0, 8, _ =>
        {
            using var packed = Packed();
            Libraries.Unpack(packed, root.Path, "1.2.3", false).ForEach(file => file.Dispose());
        });
        Unpack(root.Path, false);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(112)]
    public void A_full_drive_is_named_with_the_space_that_is_needed(int error)
    {
        using var root = new TestFolder();
        var folder = Directory.CreateDirectory(Path.Join(root.Path, "Sukod", "1.2.3")).FullName;
        using var packed = new Watched(() =>
        {
            if (Directory.GetFileSystemEntries(folder).Length > 0)
                throw new IOException("", unchecked((int)0x80070000) | error);
        });

        var message = Assert.Throws<IOException>(() => Libraries.Unpack(packed, root.Path, "1.2.3", false)).Message;
        Assert.Equal($"The drive is full. It needs about {ByteSize.Format(First.Length + Second.Length)} for {folder}.", message);
        Assert.Empty(Directory.GetFileSystemEntries(folder));
    }

    /// <summary>The packed files, with an action that runs before each time they are read.</summary>
    private sealed class Watched(Action beforeRead) : MemoryStream(Packed().ToArray())
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            beforeRead();
            return base.Read(buffer, offset, count);
        }
    }

    [Fact]
    public void Program_files_is_protected_and_a_folder_of_the_user_is_not()
    {
        using var folder = new TestFolder();
        folder.File("file");

        Assert.True(Libraries.IsProtected(new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))));
        Assert.True(Libraries.IsProtected(new FileInfo(Path.Join(Environment.SystemDirectory, "kernel32.dll"))));
        Assert.False(Libraries.IsProtected(new DirectoryInfo(folder.Path)));
        Assert.False(Libraries.IsProtected(new FileInfo(folder["file"])));
    }

    [Fact]
    public void Administrators_are_never_told_to_delete_the_folder_of_all_programs()
    {
        using var root = new TestFolder();
        using var packed = Packed();

        var error = Assert.Throws<IOException>(() => Libraries.Unpack(packed, root.Path, "1.2.3", true));
        Assert.Equal(
            $"The rights of {root.Path} were changed so that other programs can write to it. "
            + "Sukod can't run with administrator rights here, but it can without them.",
            error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(root.Path));
    }

    /// <summary>With administrator rights, which the tests have on GitHub.</summary>
    [Fact]
    public void Administrators_only_load_from_a_folder_that_nobody_else_can_change()
    {
        using var root = new ProgramFolder();
        var folder = Unpack(root.Path, true);

        foreach (var item in (string[])[folder, Path.GetDirectoryName(folder)!])
        {
            var security = new DirectoryInfo(item).GetAccessControl();
            Assert.Equal(
                "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)",
                security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access));
        }

        // a changed file, and one that is right but could be changed by everyone
        File.WriteAllBytes(folder + @"\first.dll", Second);
        var open = new FileInfo(folder + @"\second.dll");
        var rights = open.GetAccessControl();
        rights.AddAccessRule(EveryoneMay(FileSystemRights.Write));
        open.SetAccessControl(rights);
        Assert.False(Libraries.IsProtected(open));

        Unpack(root.Path, true);
        Assert.True(Libraries.IsProtected(new FileInfo(folder + @"\second.dll")));
    }

    [Theory]
    [InlineData("Sukod")]
    [InlineData(@"Sukod\1.2.3")]
    public void Administrators_refuse_a_folder_that_others_can_change(string name)
    {
        using var root = new ProgramFolder();
        var folder = Directory.CreateDirectory(Path.Join(root.Path, name));
        var rights = folder.GetAccessControl();
        rights.AddAccessRule(EveryoneMay(FileSystemRights.CreateFiles));
        folder.SetAccessControl(rights);

        Refuses(root, folder.FullName);

        rights.RemoveAccessRule(EveryoneMay(FileSystemRights.CreateFiles));
        rights.SetOwner(WindowsIdentity.GetCurrent().User!);
        folder.SetAccessControl(rights);
        Refuses(root, folder.FullName);
    }

    [Theory]
    [InlineData("Sukod")]
    [InlineData(@"Sukod\1.2.3")]
    public void Administrators_follow_no_link(string name)
    {
        using var root = new ProgramFolder();
        using var target = new TestFolder();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Join(root.Path, name))!);
        TestFolder.Run("cmd", "/c", "mklink", "/J", Path.Join(root.Path, name), target.Path);

        Refuses(root, Path.Join(root.Path, name));
        Assert.Empty(Directory.GetFileSystemEntries(target.Path));
    }

    private static void Refuses(ProgramFolder root, string folder)
    {
        using var packed = Packed();
        Assert.Equal(
            $"With administrator rights it needs a folder that other programs can't change, and {folder} isn't one. "
            + "Rename or delete that folder and start Sukod again.",
            Assert.Throws<IOException>(() => Libraries.Unpack(packed, root.Path, "1.2.3", true)).Message);
    }

    private static FileSystemAccessRule EveryoneMay(FileSystemRights rights) =>
        new(new SecurityIdentifier(WellKnownSidType.WorldSid, null), rights, AccessControlType.Allow);

    /// <summary>A new folder in Program Files, deleted at the end.</summary>
    private sealed class ProgramFolder : IDisposable
    {
        private readonly DirectoryInfo _folder;

        public ProgramFolder()
        {
            // on GitHub these tests must never be left out
            Assert.SkipUnless(
                Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
                "Needs administrator rights.");
            _folder = Directory.CreateDirectory(
                $@"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)}\sukod-test-{Guid.NewGuid():N}");
        }

        public string Path => _folder.FullName;

        public void Dispose() => TestFolder.Delete(_folder);
    }
}
