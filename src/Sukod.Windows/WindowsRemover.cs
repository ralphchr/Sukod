using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sukod.Core;
using static Sukod.Windows.Native;

namespace Sukod.Windows;

public sealed unsafe partial class WindowsRemover : IFileRemover
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;
    private const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    // no dialogs at all, and never give up on the bin without an error
    private const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
        FOFX_RECYCLEONDELETE = 0x80000, FOFX_EARLYFAILURE = 0x100000;

    private const uint SIGDN_FILESYSPATH = 0x80058000;

    private readonly WindowsLister _lister = new();
    private BinRoom? _lastRoom;

    /// <summary>Where Windows keeps the user's Recycle Bin settings per volume. Tests use their own key.</summary>
    internal string SettingsKey { get; init; } =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";

    public bool CanRecycle(string path)
    {
        try
        {
            return IsPlain(path) && RoomInBin(path) is { } room && SizeUpTo(path, room) <= room;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false; // unknown content could be too big, and Windows would then delete it for good
        }
    }

    public void Recycle(string path)
    {
        if (!CanRecycle(path))
            throw new IOException("This item can't go to the Recycle Bin.");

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
    /// Largest item the bin takes from this path, or null when there is no bin. Asking Windows takes long compared to the
    /// rest, so files from one folder share the answer for a second.
    /// </summary>
    private long? RoomInBin(string path)
    {
        if (Path.GetDirectoryName(path) is not { } folder)
            return null;
        var last = _lastRoom;
        if (last?.Folder != folder || Environment.TickCount64 - last.At > 1000)
            _lastRoom = last = new BinRoom(folder, FindRoom(folder), Environment.TickCount64);
        return last.Room;
    }

    private long? FindRoom(string folder)
    {
        var root = new char[folder.Length + 2];
        fixed (char* start = root)
        {
            if (!GetVolumePathName(folder, start, root.Length))
                return null;
        }

        var rootPath = new string(root, 0, Array.IndexOf(root, '\0'));
        var volume = stackalloc char[64];
        // network and "subst" drives have no volume name, and removable drives have no bin
        if (new DriveInfo(rootPath).DriveType != DriveType.Fixed || !GetVolumeNameForVolumeMountPoint(rootPath, volume, 64))
            return null;
        if (IsSet(Registry.CurrentUser, PolicyKey, "NoRecycleFiles") || IsSet(Registry.LocalMachine, PolicyKey, "NoRecycleFiles"))
            return null;

        var name = new string(volume); // \\?\Volume{id}\
        var key = $@"{SettingsKey}\{name[name.IndexOf('{')..^1]}";
        if (IsSet(Registry.CurrentUser, key, "NukeOnDelete"))
            return null;
        using var settings = Registry.CurrentUser.OpenSubKey(key);
        if (settings?.GetValue("MaxCapacity") is int megabytes)
            return (long)(uint)megabytes << 20;
        // never used yet: Windows starts with about 5 percent of the volume
        return GetDiskFreeSpaceEx(rootPath, 0, out var total, out _) ? total / 20 : null;
    }

    private static bool IsSet(RegistryKey root, string key, string value)
    {
        using var opened = root.OpenSubKey(key);
        return opened?.GetValue(value) is int and not 0;
    }

    /// <summary>Size of a file or of everything in a folder. Stops counting above the limit.</summary>
    private long SizeUpTo(string path, long limit)
    {
        var item = _lister.Read(Path.GetDirectoryName(path)!, Path.GetFileName(path), CancellationToken.None)
            ?? throw new FileNotFoundException(null, path);
        var size = item.Size;
        var folders = new Stack<string>();
        if ((item.Flags & Kind) == EntryFlags.Folder)
            folders.Push(path);
        var entries = new List<NewEntry>();
        while (size <= limit && folders.TryPop(out var folder))
        {
            entries.Clear();
            // the only issue it reports is a bad date; sizes are part of the listing, and an unreadable folder throws
            _lister.List(folder, entries, [], CancellationToken.None);
            foreach (var entry in entries)
            {
                var inside = Path.Join(folder, entry.Name);
                if (!IsPlain(inside))
                    throw new IOException("The shell can't handle a name in this folder.");
                size += entry.Size;
                if ((entry.Flags & Kind) == EntryFlags.Folder)
                    folders.Push(inside);
            }
        }

        return size;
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
            FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE);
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

    private sealed record BinRoom(string Folder, long? Room, long At);

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid type, out IShellItem item);

    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid wanted, out IFileOperation operation);
}
