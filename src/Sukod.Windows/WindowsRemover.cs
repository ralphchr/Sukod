using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sukod.Core;
using static Sukod.Windows.Native;

namespace Sukod.Windows;

public sealed unsafe partial class WindowsRemover : IFileRemover
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    // no dialogs at all, never give up on the bin without an error, and leave "report_files" alone when "report.htm" goes
    private const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
        FOF_NO_CONNECTED_ELEMENTS = 0x2000, FOFX_RECYCLEONDELETE = 0x80000, FOFX_EARLYFAILURE = 0x100000;

    private const uint KF_FLAG_DONT_VERIFY = 0x4000; // the folder may be on a drive that isn't plugged in
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    private readonly WindowsLister _lister = new();
    private FolderRoot? _lastRoot;
    private BinRoom? _lastRoom;

    private readonly Lock _gate = new();

    /// <summary>Where Windows keeps the user's Recycle Bin settings. Tests use their own key.</summary>
    internal string SettingsKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";

    internal string PolicyKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    public bool CanRecycle(string path) => MeasureForBin(path) is not null;

    public void Recycle(string path)
    {
        // one at a time, so that each item counts what the ones before it took up
        lock (_gate)
        {
            if (MeasureForBin(path) is not { } size)
                throw new IOException("This item can't go to the Recycle Bin.");
            try
            {
                RecycleOnShellThread(path);
            }
            catch
            {
                _lastRoom = null; // it may have moved all the same
                throw;
            }

            if (_lastRoom is { } last)
                _lastRoom = last with { Room = last.Room - size };
        }
    }

    /// <summary>Size of an item, or null when Windows would delete it for good, or something else for its sake.</summary>
    private long? MeasureForBin(string path)
    {
        try
        {
            return IsPlain(path) && RoomInBin(path) is { } room && SizeUpTo(path, room) is var size && size <= room
                ? size
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // unknown content could be too big
        }
    }

    private static void RecycleOnShellThread(string path)
    {
        // the shell only works on a thread of this kind
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RecycleHere(path);
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw failure is IOException or UnauthorizedAccessException ? failure : new IOException(failure.Message, failure);
    }

    public void DeletePermanently(string path, in NewEntry expected)
    {
        var longPath = WindowsLister.LongPath(path);
        // a colon after the drive letter names a hidden part of a file, not the file
        if (longPath.LastIndexOf(':') > @"\\?\X".Length)
            throw new IOException("Alternate data streams can't be deleted.");

        using var file = CreateFile(
            longPath, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ_DELETE, 0, OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL, 0);
        if (file.IsInvalid)
            throw WindowsLister.Failure(Marshal.GetLastPInvokeError(), path);

        var tag = stackalloc uint[2];
        if (!GetFileInformationByHandle(file, out var info)
            || !GetFileInformationByHandleEx(file, FileAttributeTagInfo, tag, 2 * sizeof(uint)))
            throw WindowsLister.Failure(Marshal.GetLastPInvokeError(), path);

        var kind = WindowsLister.ToFlags(info.dwFileAttributes, tag[1]) & Kind;
        var isFolder = (kind & EntryFlags.Folder) != 0;
        WindowsLister.TryGetSeconds(info.ftLastWriteTime, out var modified);
        if (kind != (expected.Flags & Kind)
            || (!isFolder && ((long)info.nFileSizeHigh << 32 | info.nFileSizeLow, modified) != (expected.Size, expected.Modified))
            || (expected.FileId != 0 && !HasId(file, info, expected.FileId)))
            throw new IOException("It changed after it was checked, so it was not deleted.");

        // delete, at once instead of after the last handle closes, and also when read-only
        var how = 0x1u | 0x2 | 0x10;
        if (SetFileInformationByHandle(file, FileDispositionInfoEx, &how, sizeof(uint)))
            return;
        var error = Marshal.GetLastPInvokeError();
        byte delete = 1;
        // file systems other than NTFS only know the older way
        if (error is not (ERROR_INVALID_PARAMETER or ERROR_NOT_SUPPORTED or ERROR_INVALID_FUNCTION)
            || !SetFileInformationByHandle(file, FileDispositionInfo, &delete, 1))
            throw WindowsLister.Failure(Marshal.GetLastPInvokeError(), path);
    }

    private static bool HasId(Microsoft.Win32.SafeHandles.SafeFileHandle file, in BY_HANDLE_FILE_INFORMATION info, UInt128 id)
    {
        var known = stackalloc ulong[3]; // volume, then the id
        return GetFileInformationByHandleEx(file, FileIdInfo, known, 3 * sizeof(ulong))
            ? *(UInt128*)(known + 1) == id
            : ((ulong)info.nFileIndexHigh << 32 | info.nFileIndexLow) == id;
    }

    /// <summary>False when the shell would turn the path into another one, for example "file." into "file".</summary>
    private static bool IsPlain(string path) =>
        !path.StartsWith(@"\\", StringComparison.Ordinal) && Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path;

    /// <summary>
    /// Free space in the bin this path would go to, or null when there is none or that can't be told for sure. When a bin
    /// is full, Windows deletes its oldest items for good. Asking takes long, so the answer is used for a second.
    /// </summary>
    private long? RoomInBin(string path)
    {
        if (Path.GetDirectoryName(path) is not { } folder || VolumeRoot(folder) is not { } root
            || IsInside(path, root + "$Recycle.Bin") || HasOwnBin(folder))
            return null;
        if (Recent(root) is { } known)
            return known.Room;
        // not while something is on its way into the bin, or the answer would be out of date from the start
        lock (_gate)
        {
            if (Recent(root) is { } meanwhile)
                return meanwhile.Room;
            var room = FindRoom(root);
            _lastRoom = new BinRoom(root, room, Environment.TickCount64);
            return room;
        }
    }

    private BinRoom? Recent(string root) =>
        _lastRoom is { } last && last.Root == root && Environment.TickCount64 - last.At <= 1000 ? last : null;

    /// <summary>The drive or mounted folder a folder is in. This is slow too, and most items share their folder.</summary>
    private string? VolumeRoot(string folder)
    {
        var last = _lastRoot;
        if (last?.Folder == folder)
            return last.Root;
        var buffer = new char[folder.Length + 2];
        fixed (char* start = buffer)
        {
            if (!GetVolumePathName(folder, start, buffer.Length))
                return null;
            _lastRoot = last = new FolderRoot(folder, new string(start));
        }

        return last.Root;
    }

    private long? FindRoom(string root)
    {
        // Windows only promises an answer about the bin for drives, and nobody tested volumes mounted in a folder
        if (root is not [_, ':', '\\'])
            return null;
        var name = stackalloc char[64];
        // network and "subst" drives have no volume name, and removable drives have no bin
        if (!GetVolumeNameForVolumeMountPoint(root, name, 64))
            return null;
        var volume = new string(name); // \\?\Volume{id}\
        if (GetDriveType(volume) != DRIVE_FIXED || HasPolicy())
            return null;

        using var settings = Registry.CurrentUser.OpenSubKey($@"{SettingsKey}\Volume\{volume[volume.IndexOf('{')..^1]}");
        if (settings?.GetValue("NukeOnDelete") is int and not 0 || UsedInBin(root) is not { } used)
            return null;
        if (settings?.GetValue("MaxCapacity") is int megabytes)
            return ((long)(uint)megabytes << 20) - used;
        // never used yet: Windows starts with 5 percent of the volume, and a bit more on small ones
        return GetDiskFreeSpaceEx(root, 0, out var total, out _) ? total / 20 - used : null;
    }

    /// <summary>Size of what is in the bin of a volume, or null when Windows can't tell.</summary>
    internal static long? UsedInBin(string root)
    {
        var info = stackalloc long[3]; // SHQUERYRBINFO: its own size, bytes, items
        info[0] = 3 * sizeof(long);
        return SHQueryRecycleBin(root, info) >= 0 ? info[1] : null;
    }

    /// <summary>True when an administrator turned the bin off or limited its size.</summary>
    private bool HasPolicy()
    {
        using var user = Registry.CurrentUser.OpenSubKey(PolicyKey);
        using var machine = Registry.LocalMachine.OpenSubKey(PolicyKey);
        return user?.GetValue("NoRecycleFiles") is int and not 0 || machine?.GetValue("NoRecycleFiles") is int and not 0
            || user?.GetValue("RecycleBinSize") is not null || machine?.GetValue("RecycleBinSize") is not null;
    }

    /// <summary>True for folders such as Documents that were moved and then have bin settings of their own.</summary>
    private bool HasOwnBin(string folder)
    {
        using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
        foreach (var kind in settings?.GetSubKeyNames() ?? [])
        {
            if (kind == "Volume")
                continue;
            using var folders = settings!.OpenSubKey(kind);
            foreach (var id in folders?.GetSubKeyNames() ?? [])
            {
                if (!Guid.TryParse(id, out var known) || SHGetKnownFolderPath(known, KF_FLAG_DONT_VERIFY, 0, out var path) < 0
                    || path is null || IsInside(folder, path))
                    return true;
            }
        }

        return false;
    }

    private static bool IsInside(string path, string folder) =>
        (path + '\\').StartsWith(folder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>Size of a file or of everything in a folder. Stops counting above the limit.</summary>
    private long SizeUpTo(string path, long limit)
    {
        var item = _lister.Read(Path.GetDirectoryName(path)!, Path.GetFileName(path), CancellationToken.None)
            ?? throw new FileNotFoundException(null, path);
        var size = Check(item);
        var folders = new Stack<string>();
        if ((item.Flags & Kind) == EntryFlags.Folder)
            folders.Push(path);
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        while (size <= limit && folders.TryPop(out var folder))
        {
            entries.Clear();
            _lister.List(folder, entries, issues, CancellationToken.None);
            if (issues.Any(issue => issue.Detail != WindowsLister.InvalidDate))
                throw new IOException("Part of this folder is unknown.");
            foreach (var entry in entries)
            {
                var inside = Path.Join(folder, entry.Name);
                if (!IsPlain(inside))
                    throw new IOException("The shell can't handle a name in this folder.");
                size += Check(entry);
                if ((entry.Flags & Kind) == EntryFlags.Folder)
                    folders.Push(inside);
            }
        }

        return size;

        // moving a file that is only stored online could download it, or delete it for good
        static long Check(in NewEntry entry) => (entry.Flags & EntryFlags.CloudOnly) == 0
            ? entry.Size
            : throw new IOException("Files that are only stored online can't be recycled.");
    }

    private static void RecycleHere(string path)
    {
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item));
        var found = item.GetDisplayName(SIGDN_FILESYSPATH);
        if (!found.Equals(path, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(found) != Path.GetFileName(path))
            throw new IOException("Windows found another item under this name.");

        Marshal.ThrowExceptionForHR(CoCreateInstance(
            new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), 0, 1, typeof(IFileOperation).GUID, out var operation));
        var sink = new RecycleOnly();
        operation.SetOperationFlags(
            FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_NO_CONNECTED_ELEMENTS
            | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE);
        operation.Advise(sink);
        operation.DeleteItem(item, 0);
        var result = operation.PerformOperations();
        if (sink.Recycled)
            return;

        var error = sink.Result < 0 ? sink.Result : result;
        throw (uint)error switch
        {
            0x80270021 or 0x80270022 or 0x80270002 or 0x80070005 => new UnauthorizedAccessException("Access is denied."),
            0x80270027 or 0x80270028 or 0x80070020 => WindowsLister.Failure(32, path),
            0x80270023 => new FileNotFoundException("The item no longer exists.", path),
            _ => new IOException($"Windows didn't move it to the Recycle Bin (0x{error:X8}).", error),
        };
    }

    private sealed record FolderRoot(string Folder, string Root);

    private sealed record BinRoom(string Root, long? Room, long At);

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid type, out IShellItem item);

    [LibraryImport("shell32", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBin(string root, long* info);

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHGetKnownFolderPath(in Guid folder, uint flags, nint user, out string? path);

    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid wanted, out IFileOperation operation);
}
