using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;
using Sukod.Droid.Shell;
using static Sukod.Droid.Libc;

namespace Sukod.Droid;

/// <summary>Lists folders with the rights of the app itself.</summary>
public sealed unsafe partial class AndroidLister : IFileLister
{
    public bool ReportsSizeOnDisk => true;

    /// <summary>
    /// The exact names in the folder that Read looked at last. Walking through 20,000 files takes a third of a second,
    /// and a deletion reads every file alone.
    /// </summary>
    private static KeptNames? _kept;

    private sealed record KeptNames(string Folder, HashSet<string> Names, long At);

    /// <summary>Without this permission Android leaves files out of shared folders and gives no sign of it.</summary>
    private readonly bool _seesAllFiles = Android.OS.Environment.IsExternalStorageManager;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        var hidden = WhyIncomplete(folder);
        if (hidden is not null)
            issues.Add(new ScanIssue(folder, IssueReason.BlockedBySystem, hidden));
        try
        {
            Query(folder, null, entries, issues, cancel);
        }
        catch (UnauthorizedAccessException) when (hidden is not null)
        {
            // already reported
        }
    }

    public NewEntry? Read(string folder, string name, CancellationToken cancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (WhyIncomplete(folder) is { } hidden)
            throw new UnauthorizedAccessException(hidden);
        // Shared storage ignores letter case, so the names decide which file is meant. Within these two seconds, a file
        // that was replaced by one with another letter case is taken for the old one. Whoever deletes it still compares
        // size and date with the scan, so only a file that looks the same in both can be deleted under its new name.
        if (_kept is { } kept && kept.Folder == folder && Environment.TickCount64 - kept.At <= 2000
            && kept.Names.Contains(name) && ReadFresh(folder, name) is { } entry)
            return entry;

        var found = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        Query(folder, (name, names), found, issues, cancel);
        _kept = new KeptNames(folder, names, Environment.TickCount64);
        // a listed file that can't be read is unknown, whatever the error says, and not gone
        if (issues.Count > 0)
            throw new IOException(issues[0].Detail);
        return found.Count > 0 ? found[0] : null;
    }

    internal static void ForgetNames() => _kept = null;

    /// <summary>Null when anything is wrong, and then the whole folder tells what.</summary>
    private static NewEntry? ReadFresh(string folder, string name)
    {
        fixed (byte* path = PathBytes($"{folder.TrimEnd('/')}/{name}"))
            return TryGetStatus(AT_FDCWD, path, out var status, fresh: true) ? ToEntry(name, status) : null;
    }

    private string? WhyIncomplete(string folder) =>
        SharedStorage.IsPrivate(folder) ? "Android keeps the files of other apps private."
        : !_seesAllFiles && SharedStorage.Contains(folder) ? "Android hides files here until \"All files access\" is turned on."
        : null;

    /// <param name="only">The exact name of the one entry to read, and a set that gets all names. Null reads everything.</param>
    private static void Query(
        string folder, (string Name, HashSet<string> All)? only, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        nint directory;
        fixed (byte* path = PathBytes(folder))
            directory = opendir(path);
        if (directory == 0)
            throw Failure(Marshal.GetLastPInvokeError(), folder);

        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var item = readdir(directory);
                if (item == null)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == 0)
                        return;
                    throw Failure(error, folder);
                }

                var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(item + NameAt);
                var name = UnixName.Decode(bytes);
                if (name is "." or "..")
                    continue;
                only?.All.Add(name);
                if (only is null || only.Value.Name == name)
                    entries.Add(Read(directory, item, name, folder, issues));
            }
        }
        finally
        {
            _ = closedir(directory);
        }
    }

    public Stream OpenRead(string path)
    {
        fixed (byte* bytes = PathBytes(path))
        {
            if (!TryGetStatus(AT_FDCWD, bytes, out var status))
                throw Failure(Marshal.GetLastPInvokeError(), path);
            if ((status.Mode & S_IFMT) != S_IFREG)
                throw new IOException($"Not a regular file: {path}");

            var file = OpenForReading(bytes);
            if (file < 0)
                throw Failure(Marshal.GetLastPInvokeError(), path);
            return new FileStream(new SafeFileHandle(file, true), FileAccess.Read);
        }
    }

    private static NewEntry Read(nint directory, byte* item, string name, string folder, List<ScanIssue> issues)
    {
        if (!TryGetStatus(dirfd(directory), item + NameAt, out var status))
        {
            var error = Marshal.GetLastPInvokeError();
            var failure = Failure(error, name);
            issues.Add(new ScanIssue(
                $"{folder.TrimEnd('/')}/{name}",
                failure is UnauthorizedAccessException ? IssueReason.AccessDenied
                : failure is FileNotFoundException ? IssueReason.Vanished
                : IssueReason.ReadError,
                failure.Message));
            var flags = name[0] == '.' ? EntryFlags.Hidden : EntryFlags.None;
            // the listing still knows the type; an unknown one counts as a folder, so that its parent can't be deleted
            flags |= item[TypeAt] switch
            {
                DT_DIR or DT_UNKNOWN => EntryFlags.Folder | EntryFlags.Unreadable,
                DT_LNK => EntryFlags.Link,
                _ => EntryFlags.None,
            };
            return new NewEntry(name, 0, 0, 0, flags);
        }

        return ToEntry(name, status);
    }

    internal static NewEntry ToEntry(string name, in FileStatus status)
    {
        var flags = name[0] == '.' ? EntryFlags.Hidden : EntryFlags.None;
        // 0 means that the date is unknown, and this one was read
        var modified = (uint)Math.Clamp(status.Modified, 1, uint.MaxValue);
        // the same for all hard links of a file, but not for a file that is also visible through another mount
        var id = new UInt128((ulong)status.DeviceMajor << 32 | status.DeviceMinor, status.Inode);
        return (status.Mode & S_IFMT) switch
        {
            S_IFDIR => new NewEntry(name, 0, 0, modified, flags | EntryFlags.Folder, id),
            S_IFLNK => new NewEntry(name, status.Size, status.Blocks * 512, modified, flags | EntryFlags.Link, id),
            _ => new NewEntry(name, status.Size, status.Blocks * 512, modified, flags, id),
        };
    }
}
