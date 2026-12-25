using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Sukod.Core;

/// <summary>Asks Windows where a folder really is.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsPath
{
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    // needed for folders, and never downloads anything
    private const uint BackupSemantics = 0x02000000, OpenNoRecall = 0x00100000;
    private const uint DriveLetterName = 0, VolumeIdName = 1;

    /// <summary>
    /// The path after links, mounted folders, subst drives and short names. A path that doesn't exist comes back
    /// unchanged, because nothing can be deleted there. Null when Windows can't tell.
    /// </summary>
    public static string? Real(string path)
    {
        path = path.Replace('/', '\\');
        if (path.Split('\\').Any(part => part is "." or ".."))
            path = Path.GetFullPath(path);
        // without this prefix Windows would open "name" instead of "name."
        var exact = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        using var folder = CreateFileW(exact, 0, ShareAll, 0, OpenExisting, BackupSemantics | OpenNoRecall, 0);
        if (folder.IsInvalid)
            // file or path not found
            return Marshal.GetLastPInvokeError() is 2 or 3 ? path : null;

        // volumes without a drive letter only have an id
        return Name(folder, DriveLetterName) ?? Name(folder, VolumeIdName);
    }

    private static string? Name(SafeFileHandle folder, uint kind)
    {
        // the longest path Windows allows
        var name = new char[1 << 15];
        var length = GetFinalPathNameByHandleW(folder, name, (uint)name.Length, kind);
        return length == 0 || length >= name.Length ? null : new string(name, 0, (int)length);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
