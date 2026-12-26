using System.Runtime.InteropServices;
using Sukod.Droid.Shell;

namespace Sukod.Droid;

/// <summary>Functions of Android's C library. The offsets are the same on ARM64 and x64.</summary>
internal static unsafe partial class Libc
{
    public const int EPERM = 1, ENOENT = 2, EACCES = 13, EBUSY = 16, ENOSYS = 38;
    public const int AT_FDCWD = -100;
    public const byte DT_UNKNOWN = 0, DT_DIR = 4, DT_LNK = 10;
    public const uint S_IFMT = 0xF000, S_IFDIR = 0x4000, S_IFREG = 0x8000, S_IFLNK = 0xA000;

    private const int O_CLOEXEC = 0x80000;
    private const int AT_SYMLINK_NOFOLLOW = 0x100, AT_NO_AUTOMOUNT = 0x800, AT_STATX_FORCE_SYNC = 0x2000,
        AT_REMOVEDIR = 0x200;
    private const uint STATX_BASIC_STATS = 0x7FF;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public struct FileStatus
    {
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
        [FieldOffset(48)] public long Blocks;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint opendir(byte* path);

    [LibraryImport("libc", SetLastError = true)]
    public static partial byte* readdir(nint directory);

    [LibraryImport("libc")]
    public static partial int closedir(nint directory);

    [LibraryImport("libc")]
    public static partial int dirfd(nint directory);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int open(byte* path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int statx(int directory, byte* path, int flags, uint mask, out FileStatus status);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fstatat(int directory, byte* path, byte* status, int flags);

    /// <summary>Positions of type and name in what <see cref="readdir"/> returns.</summary>
    public const int TypeAt = 18, NameAt = 19;

    /// <summary>False on kernels before 4.11, which some phones with Android 11 still have.</summary>
    internal static bool HasStatx { get; set; } = true;

    /// <summary>Reads size and type without following links. False sets the last error.</summary>
    /// <param name="fresh">Asks the storage itself instead of accepting what the system still has in memory.</param>
    public static bool TryGetStatus(int directory, byte* name, out FileStatus status, bool fresh = false)
    {
        if (HasStatx)
        {
            var flags = AT_SYMLINK_NOFOLLOW | AT_NO_AUTOMOUNT | (fresh ? AT_STATX_FORCE_SYNC : 0);
            if (statx(directory, name, flags, STATX_BASIC_STATS, out status) == 0)
                return true;
            if (Marshal.GetLastPInvokeError() != ENOSYS)
                return false;
            HasStatx = false;
        }

        // struct stat: only the position of the mode differs between the two processor types
        var old = stackalloc byte[256];
        status = default;
        if (fstatat(directory, name, old, AT_SYMLINK_NOFOLLOW) != 0)
            return false;
        var device = *(ulong*)old;
        status = new FileStatus
        {
            Mode = (ushort)*(uint*)(old + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 16 : 24)),
            Inode = *(ulong*)(old + 8),
            Size = *(long*)(old + 48),
            Blocks = *(long*)(old + 64),
            Modified = *(long*)(old + 88),
            DeviceMajor = (uint)(device >> 8 & 0xFFF | device >> 32 & 0xFFFFF000),
            DeviceMinor = (uint)(device & 0xFF | device >> 12 & 0xFFFFFF00),
        };
        return true;
    }

    public static int OpenForReading(byte* path) => open(path, O_CLOEXEC);

    /// <summary>Opens a folder, but not a link to one.</summary>
    public static int OpenFolder(byte* path) =>
        // O_DIRECTORY and O_NOFOLLOW are not the same on the two processor types
        open(path, O_CLOEXEC | (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 | 0x8000 : 0x10000 | 0x20000));

    /// <summary>Removes a file, a link or an empty folder.</summary>
    public static bool Unlink(int folder, byte* name, bool isFolder) => unlinkat(folder, name, isFolder ? AT_REMOVEDIR : 0) == 0;

    [LibraryImport("libc", SetLastError = true)]
    private static partial int unlinkat(int folder, byte* name, int flags);

    /// <summary>The exact bytes of a path, ending in a zero.</summary>
    public static byte[] PathBytes(string path) => [.. UnixName.Encode(path), 0];

    public static Exception Failure(int error, string path)
    {
        var message = $"{Marshal.GetPInvokeErrorMessage(error)} ({error})";
        return error switch
        {
            EACCES or EPERM => new UnauthorizedAccessException(message),
            ENOENT => new FileNotFoundException(message, path),
            EBUSY => new IOException(message, unchecked((int)0x80070020)),
            _ => new IOException(message),
        };
    }
}
