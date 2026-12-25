namespace Sukod.Core;

[Flags]
public enum EntryFlags : ushort
{
    None = 0,
    Folder = 1 << 0,
    Hidden = 1 << 1,
    System = 1 << 2,
    /// <summary>A protected operating system file (hidden and system), or one only reachable with extra access.</summary>
    Protected = 1 << 3,
    /// <summary>A junction or symbolic link. Listed but never followed.</summary>
    Link = 1 << 4,
    /// <summary>Content is stored online. Opening it would start a download, so it is never opened.</summary>
    CloudOnly = 1 << 5,
    /// <summary>
    /// Another name of a file that is already counted. Adds nothing to size totals. The name whose full path sorts
    /// first (ordinal) is the counted one, so that two scans of the same files always agree.
    /// </summary>
    HardLinkCopy = 1 << 6,
    /// <summary>A folder whose content is unknown or incomplete: it couldn't be read, or the scan stopped before it was.</summary>
    Unreadable = 1 << 7,
    /// <summary>Only visible through Shizuku or root, so it can't be deleted from the app.</summary>
    ViewOnly = 1 << 8,
    /// <summary>Deleted after the scan.</summary>
    Removed = 1 << 9,
    /// <summary>
    /// The counted name of a file that has other names, each marked <see cref="HardLinkCopy"/>.
    /// Deleting one name frees no space while another is left.
    /// </summary>
    HardLinked = 1 << 10,
    /// <summary>Internal to <see cref="FileTree"/>: the name needs two bytes per character.</summary>
    WideName = 1 << 15,
}

/// <summary>One file or folder as reported by an <see cref="IFileLister"/>.</summary>
/// <param name="Size">Logical size in bytes. 0 for folders.</param>
/// <param name="Allocated">Size on disk in bytes, or the logical size when the platform can't tell.</param>
/// <param name="Modified">Seconds since 1970 in UTC, 0 when unknown. See <see cref="FileTree.ToSeconds"/>.</param>
/// <param name="FileId">
/// Identifies the file so that hard links are counted once. 0 when unknown. When one scan can cover several volumes,
/// the volume must be part of it, because file numbers repeat between volumes.
/// </param>
public readonly record struct NewEntry(
    string Name, long Size, long Allocated, uint Modified, EntryFlags Flags, UInt128 FileId = default);
