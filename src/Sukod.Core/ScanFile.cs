using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Sukod.Core;

/// <summary>
/// The format of saved scans: 8 bytes that identify it, a version byte, then everything else compressed with a
/// checksum. Entries are written folder by folder in the order of the tree, so every index stays the same.
/// </summary>
internal static class ScanFile
{
    private const byte Version = 1;

    private const EntryFlags KnownFlags = (EntryFlags)((int)EntryFlags.HardLinked * 2 - 1);

    private static ReadOnlySpan<byte> Magic => "SUKODSCN"u8;

    public static void Save(ScanResult scan, Stream output, CancellationToken cancel)
    {
        output.Write(Magic);
        output.WriteByte(Version);
        using var compressed = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(new BufferedStream(compressed, 1 << 16));

        var tree = scan.Tree;
        WriteText(writer, tree.RootPath);
        WriteText(writer, scan.Name);
        writer.Write((ushort)tree.Flags(FileTree.Root));
        writer.Write((byte)scan.Mode);
        writer.Write(scan.StartedAt.Ticks);
        writer.Write((short)scan.StartedAt.TotalOffsetMinutes);
        writer.Write(scan.Duration.Ticks);
        writer.Write(scan.Cancelled);
        writer.Write(scan.HasSizeOnDisk);
        writer.Write(scan.FoundOnDisk);
        writer.Write(scan.Usage is not null);
        if (scan.Usage is not null)
        {
            writer.Write(scan.Usage.Total);
            writer.Write(scan.Usage.Free);
        }

        writer.Write(scan.Issues.Count);
        foreach (var issue in scan.Issues)
        {
            WriteText(writer, issue.Path);
            writer.Write((byte)issue.Reason);
            WriteText(writer, issue.Detail);
        }

        writer.Write(tree.Count);
        for (var index = 1; index < tree.Count;)
        {
            var folder = tree.Parent(index);
            var end = index + tree.Children(folder).Count;
            writer.Write7BitEncodedInt(folder);
            writer.Write7BitEncodedInt(end - index);
            for (; index < end; index++)
            {
                if ((index & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var flags = tree.Flags(index);
                writer.Write((ushort)flags);
                WriteText(writer, tree.Name(index));
                writer.Write(tree.Modified(index) is { } modified ? FileTree.ToSeconds(modified) : 0);
                if ((flags & EntryFlags.Folder) != 0)
                    continue;
                writer.Write7BitEncodedInt64(tree.Size(index));
                writer.Write7BitEncodedInt64(tree.Allocated(index));
            }
        }
    }

    /// <param name="memoryLimit">For tests. Half of the device's memory by default.</param>
    public static ScanResult Load(Stream input, CancellationToken cancel, long? memoryLimit = null) => Open(input, reader =>
    {
        var result = Read(reader, memoryLimit, cancel);
        // reading past the end also makes the stream compare its checksum
        Check(reader.BaseStream.ReadByte() < 0);
        return result;
    });

    /// <summary>Only the beginning of the file. Whether the rest is damaged is not known yet.</summary>
    public static (string Name, DateTimeOffset StartedAt) LoadTitle(Stream input) => Open(input, reader =>
    {
        var start = ReadStart(reader);
        return (start.Name, start.StartedAt);
    });

    private static T Open<T>(Stream input, Func<BinaryReader, T> read)
    {
        var magic = new byte[Magic.Length];
        input.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
        if (!Magic.SequenceEqual(magic))
            throw new InvalidDataException("This is not a saved scan.");
        if (input.ReadByte() != Version)
            throw new InvalidDataException("This scan was saved by another version of Sukod.");
        try
        {
            using var compressed = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
            using var reader = new BinaryReader(new BufferedStream(compressed, 1 << 16));
            return read(reader);
        }
        // the tree checks indexes itself, and these are what it and the readers throw for impossible values
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or ArgumentException
            or InvalidOperationException or OverflowException)
        {
            throw Damaged(ex);
        }
        catch (OutOfMemoryException ex)
        {
            throw TooBig(ex);
        }
    }

    /// <summary>For every 256 entries: often enough, although a single text can take 256 KB.</summary>
    private static void CheckLimits(long? memoryLimit, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // nobody has checked this number on Android; if it is 0 or far too high there, only OutOfMemoryException is left
        var limit = memoryLimit ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2;
        if (limit > 0 && GC.GetTotalMemory(forceFullCollection: false) > limit)
            throw TooBig(null);
    }

    private static (string Root, string Name, EntryFlags Flags, AccessMode Mode, DateTimeOffset StartedAt) ReadStart(BinaryReader reader)
    {
        var root = ReadText(reader);
        Check(root.Length > 0);
        var name = ForTitle(ReadText(reader));
        var flags = ReadFlags(reader);
        var mode = (AccessMode)reader.ReadByte();
        Check(Enum.IsDefined(mode));
        var startedAt = new DateTimeOffset(reader.ReadInt64(), TimeSpan.FromMinutes(reader.ReadInt16()));
        return (root, name.Length > 0 ? name : ForTitle(root), flags, mode, startedAt);
    }

    /// <summary>One line that also fits into a file name, whoever made the file.</summary>
    private static string ForTitle(string text) =>
        string.Concat(text.Take(200).Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)).Trim();

    private static ScanResult Read(BinaryReader reader, long? memoryLimit, CancellationToken cancel)
    {
        var start = ReadStart(reader);
        var tree = new FileTree(start.Root);
        tree.AddFlags(FileTree.Root, start.Flags);
        var duration = new TimeSpan(reader.ReadInt64());
        var cancelled = reader.ReadBoolean();
        var hasSizeOnDisk = reader.ReadBoolean();
        var foundOnDisk = reader.ReadInt64();
        var usage = reader.ReadBoolean() ? new DriveUsage(reader.ReadInt64(), reader.ReadInt64()) : null;

        // counts in a damaged file can be anything, so nothing is reserved for them in advance
        var issues = new List<ScanIssue>();
        for (var left = reader.ReadInt32(); left > 0; left--)
        {
            if ((left & 0xFF) == 0)
                CheckLimits(memoryLimit, cancel);
            var path = ReadText(reader);
            var reason = (IssueReason)reader.ReadByte();
            Check(Enum.IsDefined(reason));
            issues.Add(new ScanIssue(path, reason, ReadText(reader)));
        }

        var total = reader.ReadInt32();
        var entries = new List<NewEntry>();
        while (tree.Count < total)
        {
            var folder = reader.Read7BitEncodedInt();
            var count = reader.Read7BitEncodedInt();
            Check(count > 0 && count <= total - tree.Count);
            entries.Clear();
            for (var i = 0; i < count; i++)
            {
                if (((tree.Count + i) & 0xFF) == 0)
                    CheckLimits(memoryLimit, cancel);
                var flags = ReadFlags(reader);
                var name = ReadText(reader);
                Check(name is not ("" or "." or "..") && !name.Contains(tree.Separator));
                var modified = reader.ReadUInt32();
                var isFolder = (flags & EntryFlags.Folder) != 0;
                var size = isFolder ? 0 : reader.Read7BitEncodedInt64();
                var allocated = isFolder ? 0 : reader.Read7BitEncodedInt64();
                Check(size >= 0 && allocated >= 0);
                entries.Add(new NewEntry(name, size, allocated, modified, flags));
            }

            tree.AddChildren(folder, CollectionsMarshal.AsSpan(entries));
        }

        Check(tree.Count == total);
        tree.Complete();
        return new ScanResult
        {
            Name = start.Name,
            Tree = tree,
            Issues = issues,
            Mode = start.Mode,
            StartedAt = start.StartedAt,
            Duration = duration,
            Cancelled = cancelled,
            HasSizeOnDisk = hasSizeOnDisk,
            FoundOnDisk = foundOnDisk,
            Usage = usage,
        };
    }

    private static EntryFlags ReadFlags(BinaryReader reader)
    {
        var flags = (EntryFlags)reader.ReadUInt16();
        Check((flags & ~KnownFlags) == 0);
        return flags;
    }

    // BinaryWriter's own strings are UTF-8, which would damage names that aren't valid text
    private static void WriteText(BinaryWriter writer, string text)
    {
        var wide = text.AsSpan().ContainsAnyExceptInRange('\0', '\u00FF');
        writer.Write7BitEncodedInt((text.Length << 1) | (wide ? 1 : 0));
        writer.Write(wide ? MemoryMarshal.AsBytes(text.AsSpan()) : Encoding.Latin1.GetBytes(text));
    }

    private static string ReadText(BinaryReader reader)
    {
        var length = reader.Read7BitEncodedInt();
        // four times the longest path there is, so a wrong length can't take much memory
        Check(length is >= 0 and < 1 << 18);
        var bytes = reader.ReadBytes((length >> 1) * ((length & 1) + 1));
        Check(bytes.Length == (length >> 1) * ((length & 1) + 1));
        return (length & 1) != 0 ? new string(MemoryMarshal.Cast<byte, char>(bytes)) : Encoding.Latin1.GetString(bytes);
    }

    private static void Check(bool valid)
    {
        if (!valid)
            throw Damaged(null);
    }

    private static InvalidDataException Damaged(Exception? cause) => new("The saved scan is damaged.", cause);

    private static IOException TooBig(Exception? cause) => new("The saved scan is too big for this device.", cause);
}
