using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;
using static Sukod.Windows.Native;

namespace Sukod.Windows;

/// <summary>Lists folders through directory handles, which also gives size on disk, link type and file id.</summary>
/// <remarks>
/// Known limits of the size on disk: very small files that NTFS keeps inside its file table report up to about 700 bytes,
/// alternate data streams are not included, and a file that is being written can show its size from before it was opened.
/// </remarks>
public sealed unsafe class WindowsLister : IFileLister
{
    private const int BufferSize = 64 * 1024; // some network shares refuse more
    private const long LastValidTime = 2650467743999999999; // the end of year 9999

    // offsets shared by all three information classes
    private const int LastWriteTime = 24, EndOfFile = 40, AllocationSize = 48, Attributes = 56, NameLength = 60, EaSize = 64;

    /// <summary>The same listing with and without file ids. Not every file system knows the first ones.</summary>
    internal static readonly (int Class, int TagAt, int IdAt, int NameAt)[] Layouts =
    [
        (19, 68, 72, 88), // FILE_ID_EXTD_DIR_INFO
        (10, EaSize, 96, 104), // FILE_ID_BOTH_DIR_INFO
        (14, EaSize, -1, 68), // FILE_FULL_DIR_INFO
    ];

    // without this, Windows may hide from us that a file is only stored online
    static WindowsLister() => _ = RtlSetProcessPlaceholderCompatibilityMode(PHCM_EXPOSE_PLACEHOLDERS);

    /// <summary>Tests start further down to cover file systems that aren't at hand.</summary>
    internal int FirstLayout { get; init; }

    public bool ReportsSizeOnDisk => true;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var handle = CreateFile(
            LongPath(folder), FILE_LIST_DIRECTORY, FILE_SHARE_ALL, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL, 0);
        if (handle.IsInvalid)
            throw Failure(Marshal.GetLastPInvokeError(), folder);

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var layout = FirstLayout;
            var started = false;
            fixed (byte* data = buffer)
            {
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (GetFileInformationByHandleEx(handle, Layouts[layout].Class, data, BufferSize))
                    {
                        started = true;
                        Read(data, layout, folder, entries, issues);
                        continue;
                    }

                    var error = Marshal.GetLastPInvokeError();
                    if (error == ERROR_NO_MORE_FILES || (!started && error == ERROR_FILE_NOT_FOUND))
                        return;
                    if (started || layout == Layouts.Length - 1 || !IsUnsupported(error))
                        throw Failure(error, folder);
                    layout++;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public Stream OpenRead(string path)
    {
        // some cloud flags only show up in a listing, and even opening such a file could start a download
        var longPath = LongPath(path);
        var find = FindFirstFile(longPath, out var data);
        if (find == -1)
            throw Failure(Marshal.GetLastPInvokeError(), path);
        FindClose(find);
        if (IsCloudOnly(data.dwFileAttributes))
            throw Failure(ERROR_CLOUD_FILE_ACCESS_DENIED, path);
        if (IsLink(data.dwFileAttributes, data.dwReserved0))
            throw new IOException($"Links are not followed: {path}");

        var file = CreateFile(
            longPath, GENERIC_READ, FILE_SHARE_ALL, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL | FILE_FLAG_SEQUENTIAL_SCAN, 0);
        if (!file.IsInvalid)
            return new FileStream(file, FileAccess.Read);
        var error = Marshal.GetLastPInvokeError();
        file.Dispose();
        throw Failure(error, path);
    }

    /// <summary>The \\?\ form: no length limit, and names ending in dots or spaces stay as they are.</summary>
    internal static string LongPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    private static void Read(
        byte* data, int layout, string folder, List<NewEntry> entries, List<ScanIssue> issues)
    {
        var (_, tagAt, idAt, nameAt) = Layouts[layout];
        for (var item = data; ; item += *(uint*)item)
        {
            var name = new string((char*)(item + nameAt), 0, *(int*)(item + NameLength) / sizeof(char));
            if (name is not ("." or ".."))
            {
                var attributes = *(uint*)(item + Attributes);
                var flags = ToFlags(attributes, *(uint*)(item + tagAt));
                var isFolder = (flags & EntryFlags.Folder) != 0;
                var size = isFolder ? 0 : *(long*)(item + EndOfFile);
                var allocated = isFolder ? 0 : *(long*)(item + AllocationSize);
                if (allocated == 0 && size > 0 && (attributes & FILE_ATTRIBUTE_SPARSE_FILE) == 0 && !IsCloudOnly(attributes))
                    allocated = MeasureAllocated(Path.Join(folder, name), size);
                var written = *(long*)(item + LastWriteTime);
                if (written is < 0 or > LastValidTime)
                {
                    issues.Add(new ScanIssue(Path.Join(folder, name), IssueReason.ReadError, "The file has an invalid date."));
                    written = 0;
                }

                entries.Add(new NewEntry(
                    name,
                    size,
                    allocated,
                    FileTree.ToSeconds(DateTime.FromFileTimeUtc(written)),
                    flags,
                    layout switch
                    {
                        0 => *(UInt128*)(item + idAt),
                        // all ones means the file system has no id for this file
                        1 when *(ulong*)(item + idAt) != ulong.MaxValue => *(ulong*)(item + idAt),
                        _ => 0,
                    }));
            }

            if (*(uint*)item == 0)
                return;
        }
    }

    /// <summary>
    /// Listings give 0 for files Windows compressed itself ("CompactOS"), and nothing in them tells these files apart.
    /// </summary>
    private static long MeasureAllocated(string path, long size)
    {
        var low = GetCompressedFileSize(LongPath(path), out var high);
        return low == INVALID_FILE_SIZE && Marshal.GetLastPInvokeError() != ERROR_SUCCESS ? size : (long)high << 32 | low;
    }

    private static EntryFlags ToFlags(uint attributes, uint tag)
    {
        var flags = EntryFlags.None;
        if ((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            flags |= EntryFlags.Folder;
        else if (IsCloudOnly(attributes))
            flags |= EntryFlags.CloudOnly;
        if ((attributes & FILE_ATTRIBUTE_HIDDEN) != 0)
            flags |= EntryFlags.Hidden;
        if ((attributes & FILE_ATTRIBUTE_SYSTEM) != 0)
            flags |= EntryFlags.System;
        if ((flags & (EntryFlags.Hidden | EntryFlags.System)) == (EntryFlags.Hidden | EntryFlags.System))
            flags |= EntryFlags.Protected;
        if (IsLink(attributes, tag))
            flags |= EntryFlags.Link;
        return flags;
    }

    private static bool IsCloudOnly(uint attributes) =>
        (attributes & (FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_OFFLINE)) != 0;

    // IsReparseTagNameSurrogate: junctions, symbolic links and mount points, but not OneDrive or compressed files
    private static bool IsLink(uint attributes, uint tag) =>
        (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 && (tag & 0x20000000) != 0;

    private static bool IsUnsupported(int error) =>
        error is ERROR_INVALID_FUNCTION or ERROR_NOT_SUPPORTED or ERROR_INVALID_PARAMETER or ERROR_INVALID_LEVEL;

    private static Exception Failure(int error, string path)
    {
        var message = $"{Marshal.GetPInvokeErrorMessage(error)} ({error})";
        return error switch
        {
            ERROR_ACCESS_DENIED => new UnauthorizedAccessException(message),
            ERROR_FILE_NOT_FOUND => new FileNotFoundException(message, path),
            ERROR_PATH_NOT_FOUND => new DirectoryNotFoundException(message),
            _ => new IOException(message, unchecked((int)0x80070000) | error),
        };
    }
}
