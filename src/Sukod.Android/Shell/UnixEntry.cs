using Sukod.Core;

namespace Sukod.Droid.Shell;

internal static class UnixEntry
{
    private const uint S_IFMT = 0xF000, S_IFDIR = 0x4000, S_IFLNK = 0xA000;

    /// <param name="id">
    /// Device and file number: the same for all hard links of a file, but not for a file that is also visible through
    /// another kind of mount.
    /// </param>
    public static NewEntry Create(string name, uint mode, long size, long blocks, long modified, UInt128 id)
    {
        var flags = name[0] == '.' ? EntryFlags.Hidden : EntryFlags.None;
        // 0 means that the date is unknown, and this one was read
        var seconds = (uint)Math.Clamp(modified, 1, uint.MaxValue);
        return (mode & S_IFMT) switch
        {
            S_IFDIR => new NewEntry(name, 0, 0, seconds, flags | EntryFlags.Folder, id),
            S_IFLNK => new NewEntry(name, size, blocks * 512, seconds, flags | EntryFlags.Link, id),
            _ => new NewEntry(name, size, blocks * 512, seconds, flags, id),
        };
    }

    public static UInt128 Id(uint major, uint minor, ulong inode) => new((ulong)major << 32 | minor, inode);

    /// <summary>Takes apart the device number that stat reports.</summary>
    public static UInt128 Id(ulong device, ulong inode) => Id(
        (uint)(device >> 8 & 0xFFF | device >> 32 & 0xFFFFF000), (uint)(device & 0xFF | device >> 12 & 0xFFFFFF00), inode);
}
