using System.Runtime.InteropServices;

namespace Sukod.Tests;

/// <summary>
/// Files that follow a fixed pattern, so that every right answer is known without scanning them. All are filled with
/// zeros, so files of the same size are duplicates.
/// </summary>
internal sealed partial class GeneratedFiles(string root, int count)
{
    private const int FilesPerFolder = 100;
    private const int LongPaths = 100;
    private const int Junctions = 10;

    private static readonly string[] Extensions = [".jpg", ".mp4", ".txt", ".cs", ".dll", ".zip", "", ".log", ".mp3", ".unknown"];

    private static readonly byte[] Content = new byte[1 << 20];

    /// <param name="Type">As in an export: File, Folder or Link.</param>
    /// <param name="IsOtherName">True for the second name of a file, which takes no space of its own.</param>
    public sealed record Entry(string Path, string Type, long Size, FileAttributes Attributes = 0, bool IsOtherName = false);

    public sealed record Counts(int Files, int Folders, long Size, int Hidden, int System, int Protected, int Links, int OtherNames);

    public string Root => root;

    private int Folders => (count + FilesPerFolder - 1) / FilesPerFolder;

    private string Extras => Path.Join(root, "extras");

    private string Marker => $"{root}.complete";

    /// <summary>Everything below the root.</summary>
    public IEnumerable<Entry> Entries()
    {
        for (var folder = 1; folder < Folders; folder++)
            yield return new(FolderAt(folder), "Folder", 0);
        for (var i = 0; i < count; i++)
            yield return new(FileAt(i), "File", SizeAt(i), AttributesAt(i));

        yield return new(Extras, "Folder", 0);
        for (var i = 0; i < count; i += 1000)
            yield return new(OtherNameAt(i), "File", SizeAt(i), AttributesAt(i), IsOtherName: true);
        for (var i = 0; i < Junctions; i++)
            yield return new(Path.Join(Extras, $"junction {i}"), "Link", 0);
        var deep = Extras;
        for (var level = 0; level < 8; level++)
            yield return new(deep = Path.Join(deep, new string('d', 50)), "Folder", 0);
        for (var i = 0; i < LongPaths; i++)
            yield return new(Path.Join(deep, $"long path {i}"), "File", 100);
    }

    public Counts Count()
    {
        var counts = new Counts(0, 0, 0, 0, 0, 0, 0, 0);
        foreach (var entry in Entries())
        {
            var (hidden, system) = (entry.Attributes.HasFlag(FileAttributes.Hidden) ? 1 : 0, entry.Attributes.HasFlag(FileAttributes.System) ? 1 : 0);
            counts = new(
                counts.Files + (entry.Type == "File" ? 1 : 0),
                // a junction is a folder too
                counts.Folders + (entry.Type != "File" ? 1 : 0),
                counts.Size + (entry.IsOtherName ? 0 : entry.Size),
                counts.Hidden + hidden,
                counts.System + system,
                counts.Protected + hidden * system,
                counts.Links + (entry.Type == "Link" ? 1 : 0),
                counts.OtherNames + (entry.IsOtherName ? 1 : 0));
        }

        return counts;
    }

    /// <summary>How many duplicates there are of each size.</summary>
    public Dictionary<long, int> Duplicates() => Entries()
        .Where(entry => entry is { Type: "File", IsOtherName: false, Size: > 0 }).CountBy(entry => entry.Size)
        .Where(size => size.Value > 1).ToDictionary();

    /// <summary>Writes the files, or leaves everything as it is when an earlier run already did.</summary>
    public void Create()
    {
        if (File.Exists(Marker))
            return;

        Assert.False(Directory.Exists(root), $"{root} is incomplete. Delete it first.");
        for (var folder = 0; folder < Folders; folder++)
            Directory.CreateDirectory(FolderAt(folder));
        Parallel.For(0, count, i =>
        {
            using (var handle = File.OpenHandle(FileAt(i), FileMode.CreateNew, FileAccess.Write))
                RandomAccess.Write(handle, Content.AsSpan(0, SizeAt(i)), 0);
            if (AttributesAt(i) != 0)
                File.SetAttributes(FileAt(i), AttributesAt(i));
        });
        foreach (var entry in Entries().SkipWhile(entry => entry.Path != Extras))
        {
            if (entry.Type == "Folder")
                Directory.CreateDirectory(entry.Path);
            else if (entry is { Type: "File", IsOtherName: false })
                File.WriteAllBytes(entry.Path, Content[..(int)entry.Size]);
            else if (entry.Type == "Link")
                // following one of these would count everything again, without an end
                Windows.TestFolder.Run("cmd", "/c", "mklink", "/J", entry.Path, root);
        }

        for (var i = 0; i < count; i += 1000)
            Assert.True(CreateHardLink(OtherNameAt(i), FileAt(i), 0));
        File.WriteAllText(Marker, "");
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

    // every thousandth file is a big and hidden one, and both are true for its second name too
    private string OtherNameAt(int i) => Path.Join(Extras, $"other name {i}");

    private static int SizeAt(int i) => (int)(i % 1000 == 0 ? 1 + i * 7L % Content.Length : i * 31L % 600);

    private static FileAttributes AttributesAt(int i) => (i % 20) switch
    {
        0 => FileAttributes.Hidden,
        1 => FileAttributes.System,
        2 => FileAttributes.Hidden | FileAttributes.System,
        _ => 0,
    };

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string name, string existing, nint security);
}
