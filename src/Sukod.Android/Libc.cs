using System.Runtime.InteropServices;
using Sukod.Droid.Shell;

namespace Sukod.Droid;

/// <summary>Functions of Android's C library. The offsets are the same on ARM64 and x64.</summary>
internal static unsafe partial class Libc
{
    public const int EPERM = 1, ENOENT = 2, EACCES = 13, EBUSY = 16;
    public const int AT_FDCWD = -100;
    public const uint S_IFMT = 0xF000, S_IFDIR = 0x4000, S_IFREG = 0x8000, S_IFLNK = 0xA000;

    private const int O_CLOEXEC = 0x80000;
    private const int AT_SYMLINK_NOFOLLOW = 0x100, AT_NO_AUTOMOUNT = 0x800;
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

    /// <summary>Position of the name in what <see cref="readdir"/> returns.</summary>
    public const int NameAt = 19;

    /// <summary>Reads size and type without following links. False sets the last error.</summary>
    public static bool TryGetStatus(int directory, byte* name, out FileStatus status) =>
        statx(directory, name, AT_SYMLINK_NOFOLLOW | AT_NO_AUTOMOUNT, STATX_BASIC_STATS, out status) == 0;

    public static int OpenForReading(byte* path) => open(path, O_CLOEXEC);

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
