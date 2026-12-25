using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sukod.Core;
using static Sukod.Droid.Libc;

namespace Sukod.Droid;

/// <summary>Deletes with the rights of the app itself, so only where Android lets the app write.</summary>
public sealed unsafe class AndroidRemover : IFileRemover
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    /// <summary>Android has no recycle bin for files in general.</summary>
    public bool CanRecycle(string path) => false;

    public void Recycle(string path) => throw new IOException("Android has no recycle bin.");

    public void DeletePermanently(string path, in NewEntry expected)
    {
        var split = path.LastIndexOf('/');
        if (split <= 0 || path[(split + 1)..] is "" or "." or "..")
            throw new IOException("This can't be deleted.");

        int folder;
        fixed (byte* parent = PathBytes(path[..split]))
            folder = OpenFolder(parent);
        if (folder < 0)
            throw Failure(Marshal.GetLastPInvokeError(), path);

        using var _ = new SafeFileHandle(folder, true);
        fixed (byte* name = PathBytes(path[(split + 1)..]))
        {
            if (!TryGetStatus(folder, name, out var status, fresh: true))
                throw Failure(Marshal.GetLastPInvokeError(), path);
            var found = AndroidLister.ToEntry(expected.Name, status);
            var isFolder = (found.Flags & EntryFlags.Folder) != 0;
            if ((found.Flags & Kind) != (expected.Flags & Kind)
                || (!isFolder && (found.Size, found.Modified) != (expected.Size, expected.Modified))
                || (expected.FileId != 0 && found.FileId != expected.FileId))
                throw new IOException("It changed after it was checked, so it was not deleted.");

            // Linux can't delete an open file, only a name. Both calls use the same open folder, so what remains is
            // the moment between them, in which another app could still put a different file under this name.
            if (!Unlink(folder, name, isFolder))
                throw Failure(Marshal.GetLastPInvokeError(), path);
        }
    }
}
