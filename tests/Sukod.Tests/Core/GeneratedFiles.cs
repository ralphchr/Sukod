using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>Files that follow a fixed pattern, so that every right answer is known without scanning them.</summary>
/// <param name="contents">
/// How many different contents the files of one size have, one byte in the middle apart. With 1 they are all duplicates.
/// </param>
internal sealed partial class GeneratedFiles(string root, int count, int contents = 1)
{
    private const int FilesPerFolder = 100;
    private const int LongPaths = 100;
    private const int Junctions = 10;

    private static readonly string[] Extensions = [".jpg", ".mp4", ".txt", ".cs", ".dll", ".zip", "", ".log", ".mp3", ".unknown"];

    // the numbers are multiples of 1000, so the sizes of the big files are all different below this
    private const int MaxSize = 1 << 20;

    private static readonly DateTime FirstDate = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    /// <param name="Number">Decides the date.</param>
    /// <param name="OtherName">Another path of the same file.</param>
    private sealed record Entry(string Path, EntryFlags Flags, int Size = 0, int Content = 0, int Number = 0, string? OtherName = null)
    {
        public bool IsFile => (Flags & EntryFlags.Folder) == 0;

        /// <summary>Of two names, the one that sorts first counts.</summary>
        public bool Counts => OtherName is null || string.CompareOrdinal(Path, OtherName) < 0;
    }

    /// <summary>What a scan has to find at one path. For a folder with everything inside it, a linked file counted once.</summary>
    /// <param name="Modified">Null when the date wasn't set.</param>
    public record struct Expected(EntryFlags Flags, long Size, long OnDisk, int Files, int Folders, DateTime? Modified);

    public string Root => root;

    private int Folders => (count + FilesPerFolder - 1) / FilesPerFolder;

    private string Extras => Path.Join(root, "extras");

    private string Marker => $"{root}.complete";

    /// <summary>Older sets have the dates of the day they were made.</summary>
    public bool HasDates => File.ReadAllText(Marker) == "dates";

    /// <summary>Everything below the root, folders before what is in them.</summary>
    private IEnumerable<Entry> Entries()
    {
        for (var folder = 1; folder < Folders; folder++)
            yield return new(FolderAt(folder), EntryFlags.Folder);
        for (var i = 0; i < count; i++)
            yield return FileEntry(i);

        yield return new(Extras, EntryFlags.Folder);
        for (var i = 0; i < count; i += 1000)
            yield return FileEntry(i) with { Path = OtherNameAt(i), OtherName = FileAt(i) };
        for (var i = 0; i < Junctions; i++)
            yield return new(Path.Join(Extras, $"junction {i}"), EntryFlags.Folder | EntryFlags.Link);
        // too large to be read whole at first, and two of them are different
        for (var i = 0; contents > 1 && i < 4; i++)
            yield return new(Path.Join(Extras, $"large {i}"), 0, 300_000, i / 2, count + i);
        var deep = Extras;
        for (var level = 0; level < 8; level++)
            yield return new(deep = Path.Join(deep, new string('d', 50)), EntryFlags.Folder);
        for (var i = 0; i < LongPaths; i++)
            yield return new(Path.Join(deep, $"long path {i}"), 0, 100, 0, i);
    }

    /// <summary>What a scan has to find, by path, added up from what was generated. The root folder is in it too.</summary>
    public Dictionary<string, Expected> Everything()
    {
        var hasDates = HasDates;
        var all = new Dictionary<string, Expected> { [root] = new(EntryFlags.Folder, 0, 0, 0, 0, null) };
        foreach (var (entry, onDisk) in Entries().AsParallel().AsOrdered().Select(entry => (entry, SizeOnDisk(entry))))
        {
            var flags = entry.Flags | (!entry.Counts ? EntryFlags.HardLinkCopy : entry.OtherName is null ? 0 : EntryFlags.HardLinked);
            all.Add(entry.Path, new(flags, entry.Size, onDisk, 0, 0, entry.IsFile && hasDates ? DateAt(entry.Number) : null));
            for (var folder = entry.Path; folder != root;)
            {
                folder = folder[..folder.LastIndexOf('\\')];
                ref var around = ref CollectionsMarshal.GetValueRefOrNullRef(all, folder);
                (around.Files, around.Folders) = entry.IsFile ? (around.Files + 1, around.Folders) : (around.Files, around.Folders + 1);
                if (entry.Counts)
                    (around.Size, around.OnDisk) = (around.Size + entry.Size, around.OnDisk + onDisk);
            }
        }

        return all;
    }

    /// <summary>The size and content of every file that isn't empty, by path, also under its second name.</summary>
    public Dictionary<string, (long Size, int Content)> Contents() =>
        Entries().Where(entry => entry.Size > 0).ToDictionary(entry => entry.Path, entry => ((long)entry.Size, entry.Content));

    /// <summary>How many files share a size and a content. Two names are one file.</summary>
    public Dictionary<(long Size, int Content), int> Duplicates() => Entries()
        .Where(entry => entry is { Size: > 0, Counts: true }).CountBy(entry => ((long)entry.Size, entry.Content))
        .Where(kind => kind.Value > 1).ToDictionary();

    /// <summary>Writes the files, or leaves everything as it is when an earlier run already did.</summary>
    public void Create()
    {
        if (File.Exists(Marker))
            return;

        Assert.False(Directory.Exists(root), $"{root} is incomplete. Delete it first.");
        for (var folder = 0; folder < Folders; folder++)
            Directory.CreateDirectory(FolderAt(folder));
        Parallel.For(0, count, i => Write(FileEntry(i)));
        foreach (var entry in Entries().SkipWhile(entry => entry.Path != Extras))
        {
            if (entry.OtherName is { } file)
                Assert.True(CreateHardLink(entry.Path, file, 0));
            else if ((entry.Flags & EntryFlags.Link) != 0)
                // following one of these would count everything again, without an end
                Windows.TestFolder.Run("cmd", "/c", "mklink", "/J", entry.Path, root);
            else if (!entry.IsFile)
                Directory.CreateDirectory(entry.Path);
            else
                Write(entry);
        }

        File.WriteAllText(Marker, "dates");

        static void Write(Entry entry)
        {
            var content = new byte[entry.Size];
            if (entry.Size > 0)
                content[entry.Size / 2] = (byte)entry.Content;
            File.WriteAllBytes(entry.Path, content);
            File.SetLastWriteTimeUtc(entry.Path, DateAt(entry.Number));
            var attributes = (entry.Flags.HasFlag(EntryFlags.Hidden) ? FileAttributes.Hidden : 0) | (entry.Flags.HasFlag(EntryFlags.System) ? FileAttributes.System : 0);
            if (attributes != 0)
                File.SetAttributes(entry.Path, attributes);
        }
    }

    /// <summary>Asks for one file at a time, while a scan reads whole folders.</summary>
    private static unsafe long SizeOnDisk(Entry entry)
    {
        if (!entry.IsFile)
            return 0;
        const uint FILE_READ_ATTRIBUTES = 0x80, FILE_SHARE_ALL = 7, OPEN_EXISTING = 3;
        const int FileStandardInfo = 1;
        using var file = CreateFile($@"\\?\{entry.Path}", FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING, 0, 0);
        var info = stackalloc long[3];
        if (file.IsInvalid || !GetFileInformationByHandleEx(file, FileStandardInfo, info, 3 * sizeof(long)))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return info[0];
    }

    // eight folders in every folder, so the tree gets several levels deep
    private string FolderAt(int folder)
    {
        var path = "";
        for (var i = folder; i > 0; i = (i - 1) / 8)
            path = Path.Join(i % 10 == 0 ? $".folder {i}" : $"folder {i}", path);
        // the root itself must not end with a separator
        return path.Length == 0 ? root : Path.TrimEndingDirectorySeparator(Path.Join(root, path));
    }

    private string FileAt(int i) =>
        Path.Join(FolderAt(i / FilesPerFolder), $"{(i % 20 == 3 ? "." : "")}file {i}{Extensions[i % Extensions.Length]}");

    private Entry FileEntry(int i) => new(FileAt(i), FlagsAt(i), SizeAt(i), ContentAt(i), i, i % 1000 == 0 ? OtherNameAt(i) : null);

    // every thousandth file is a big and hidden one, and both are true for its second name too
    private string OtherNameAt(int i) => Path.Join(Extras, $"other name {i}");

    private static int SizeAt(int i) => (int)(i % 1000 == 0 ? 1 + i * 7L % MaxSize : i * 31L % 600);

    // the sizes start over after 600 files
    private int ContentAt(int i) => i / 600 % contents;

    private static DateTime DateAt(int i) => FirstDate.AddSeconds(i * 431L);

    private static EntryFlags FlagsAt(int i) => (i % 20) switch
    {
        0 => EntryFlags.Hidden,
        1 => EntryFlags.System,
        2 => EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected,
        _ => 0,
    };

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string name, string existing, nint security);

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, void* info, int size);
}
