using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;
using Sukod.Droid.Shell;
using static Sukod.Droid.Libc;

namespace Sukod.Droid;

/// <summary>Lists folders with the rights of the app itself.</summary>
public sealed unsafe partial class AndroidLister : IFileLister
{
    public bool ReportsSizeOnDisk => true;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // the system may leave out other apps' folders here without any error, so this list is never complete
        var isPrivate = PrivateFolder().IsMatch(folder);
        if (isPrivate)
            issues.Add(new ScanIssue(folder, IssueReason.BlockedBySystem, "Android keeps the files of other apps private."));

        nint directory;
        fixed (byte* path = PathBytes(folder))
            directory = opendir(path);
        if (directory == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (isPrivate && error is EACCES or EPERM)
                return;
            throw Failure(error, folder);
        }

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

                var name = UnixName.Decode(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(item + NameAt));
                if (name is not ("." or ".."))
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
        var flags = name[0] == '.' ? EntryFlags.Hidden : EntryFlags.None;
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
            // the listing itself still tells folders and links apart; anything unclear must not look like an empty file
            flags |= item[TypeAt] switch
            {
                DT_DIR => EntryFlags.Folder | EntryFlags.Unreadable,
                DT_LNK => EntryFlags.Link,
                DT_UNKNOWN => EntryFlags.Unreadable,
                _ => EntryFlags.None,
            };
            return new NewEntry(name, 0, 0, 0, flags);
        }

        var modified = (uint)Math.Clamp(status.Modified, 0, uint.MaxValue);
        switch (status.Mode & S_IFMT)
        {
            case S_IFDIR:
                return new NewEntry(name, 0, 0, modified, flags | EntryFlags.Folder);
            case S_IFLNK:
                flags |= EntryFlags.Link;
                break;
        }

        // the same for all hard links of a file, but not for a file that is also visible through another mount
        var id = new UInt128((ulong)status.DeviceMajor << 32 | status.DeviceMinor, status.Inode);
        return new NewEntry(name, status.Size, status.Blocks * 512, modified, flags, id);
    }

    [GeneratedRegex("^/(sdcard|storage/(emulated/[0-9]+|[^/]+))/Android/(data|obb)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex PrivateFolder();
}
