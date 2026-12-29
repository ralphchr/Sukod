using System.Collections;
using System.Runtime.InteropServices;
using System.Text;

namespace Sukod.Core;

/// <summary>
/// Every entry of one scan, stored as a name plus a parent index (about 36 bytes and the name).
/// Entries are addressed by index. Adding is thread safe. Read sizes and counts only after <see cref="Complete"/>.
/// </summary>
/// <remarks>shortcut: indexes are 32 bit, so 2.1 billion entries at most; widen them if memory ever allows more.</remarks>
public sealed class FileTree
{
    public const int Root = 0;

    private const int NodeBits = 16;
    private const int NameBits = 20;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Node
    {
        /// <summary>Logical size of a file, or the index of a folder's record.</summary>
        public long Size;
        public long Allocated;
        public long NameAt;
        public int Parent;
        public uint Modified;
        public EntryFlags Flags;
        public ushort NameLength;
    }

    private struct Folder
    {
        public int FirstChild;
        public int ChildCount;
        public int Files;
        public int Folders;
        public long Size;
        public long Allocated;
    }

    // fixed-size blocks, so growing never copies existing entries
    private readonly List<Node[]> _nodes = [];
    private readonly List<Folder[]> _folders = [];
    private readonly List<byte[]> _names = [];
    private readonly Lock _gate = new();
    private int _folderCount;
    private long _nameEnd;
    private bool _completed;

    public FileTree(string rootPath)
    {
        RootPath = rootPath;
        // a backslash is a normal character in Android names, so only the start tells
        Separator = rootPath.StartsWith('/') ? '/' : '\\';
        Append(new NewEntry("", 0, 0, 0, EntryFlags.Folder), -1);
    }

    public string RootPath { get; }

    public char Separator { get; }

    /// <summary>Number of entries, including the root and removed ones. Valid indexes are 0 to Count - 1.</summary>
    public int Count { get; private set; }

    /// <summary>For <see cref="NewEntry.Modified"/>. Dates before 1970 are stored as 1 January 1970, because 0 means unknown.</summary>
    public static uint ToSeconds(DateTime utc) =>
        (uint)Math.Clamp((utc - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerSecond, 1, uint.MaxValue);

    /// <summary>Adds everything directly inside a folder and returns the index of the first entry. Call once per folder.</summary>
    public int AddChildren(int folder, ReadOnlySpan<NewEntry> entries)
    {
        lock (_gate)
        {
            ref var record = ref FolderAt(folder);
            if (record.ChildCount > 0)
                throw new InvalidOperationException("The content of this folder was already added.");

            _ = checked(Count + entries.Length);
            var first = Count;
            record.FirstChild = first;
            record.ChildCount = entries.Length;
            foreach (ref readonly var entry in entries)
                Append(entry, folder);
            return first;
        }
    }

    public void AddFlags(int index, EntryFlags flags)
    {
        lock (_gate)
            NodeAt(index).Flags |= flags;
    }

    /// <summary>Replaces what a listing said about a file. Only before <see cref="Complete"/>, which adds up the totals.</summary>
    internal void SetDetails(int index, long size, long allocated, uint modified)
    {
        lock (_gate)
        {
            if (_completed)
                throw new InvalidOperationException("The totals were already added up.");
            // a folder keeps the place of its totals there
            if (IsFolder(index))
                throw new ArgumentException("This entry is a folder.", nameof(index));
            ref var node = ref NodeAt(index);
            (node.Size, node.Allocated, node.Modified) = (size, allocated, modified);
        }
    }

    /// <summary>Adds up all folder totals without removed entries. Call once, after the last <see cref="AddChildren"/>.</summary>
    public void Complete()
    {
        lock (_gate)
            _completed = true;
        // children always come after their parent, so walking backwards finishes each folder before it is added up
        for (var i = Count - 1; i > Root; i--)
        {
            if (!Has(i, EntryFlags.Removed))
                AddToFolder(ref FolderAt(NodeAt(i).Parent), i, 1);
        }
    }

    public string Name(int index)
    {
        ref var node = ref NodeAt(index);
        var bytes = _names.Count == 0
            ? []
            : _names[(int)(node.NameAt >> NameBits)].AsSpan((int)(node.NameAt & ((1 << NameBits) - 1)), node.NameLength);
        return (node.Flags & EntryFlags.WideName) != 0
            ? new string(MemoryMarshal.Cast<byte, char>(bytes))
            : Encoding.Latin1.GetString(bytes);
    }

    public string FullPath(int index)
    {
        if (index == Root)
            return RootPath;

        var parts = new Stack<string>();
        for (var i = index; i != Root; i = NodeAt(i).Parent)
            parts.Push(Name(i));
        var path = new StringBuilder(RootPath);
        foreach (var part in parts)
        {
            if (path[^1] != Separator)
                path.Append(Separator);
            path.Append(part);
        }

        return path.ToString();
    }

    /// <summary>The entry with this path, or null. Goes through the names in every folder on the way.</summary>
    public int? Find(string path)
    {
        var root = RootPath.TrimEnd(Separator);
        if (!path.StartsWith(root, StringComparison.Ordinal) || (path.Length > root.Length && path[root.Length] != Separator))
            return null;
        var at = Root;
        foreach (var name in path[root.Length..].Split(Separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var (first, count) = Children(at);
            var next = first;
            // the length first, because it needs no text
            while (next < first + count && (NodeAt(next).NameLength != name.Length * (Has(next, EntryFlags.WideName) ? 2 : 1) || Name(next) != name))
                next++;
            if (next == first + count)
                return null;
            at = next;
        }

        return at;
    }

    /// <summary>Index of the containing folder, or -1 for the root.</summary>
    public int Parent(int index) => NodeAt(index).Parent;

    public EntryFlags Flags(int index) => NodeAt(index).Flags & ~EntryFlags.WideName;

    public bool Has(int index, EntryFlags any) => (NodeAt(index).Flags & any) != 0;

    public bool IsFolder(int index) => Has(index, EntryFlags.Folder);

    /// <summary>Logical size. For a folder, the total of everything inside, with hard links counted once.</summary>
    public long Size(int index) => IsFolder(index) ? FolderAt(index).Size : NodeAt(index).Size;

    /// <summary>Size on disk, totalled like <see cref="Size"/>.</summary>
    public long Allocated(int index) => IsFolder(index) ? FolderAt(index).Allocated : NodeAt(index).Allocated;

    /// <summary>
    /// True for a file or link whose details couldn't be read: it is listed without a size and a date, so its size of 0
    /// says nothing. An empty file with an invalid date looks the same.
    /// </summary>
    public bool HasUnknownSize(int index) => !IsFolder(index) && Size(index) == 0 && Modified(index) is null;

    /// <summary>
    /// By index, every entry whose size is only the least it can be: it couldn't be read or has an unknown size, or
    /// something inside it does, however deep. Removed entries don't count. Goes through the whole tree, so keep the result.
    /// </summary>
    public BitArray FindIncomplete()
    {
        var incomplete = new BitArray(Count);
        for (var i = 0; i < Count; i++)
        {
            if (Has(i, EntryFlags.Removed) || !(Has(i, EntryFlags.Unreadable) || HasUnknownSize(i)))
                continue;
            // the folders around one that is already marked are marked too
            for (var at = i; at >= 0 && !incomplete[at]; at = Parent(at))
                incomplete[at] = true;
        }

        return incomplete;
    }

    /// <summary>Last change in UTC, or null when unknown.</summary>
    public DateTime? Modified(int index)
    {
        var seconds = NodeAt(index).Modified;
        return seconds == 0 ? null : DateTime.UnixEpoch.AddSeconds(seconds);
    }

    /// <summary>Number of files at any depth inside a folder, or 1 for a file.</summary>
    public int FileCount(int index) => IsFolder(index) ? FolderAt(index).Files : 1;

    public int FolderCount(int index) => IsFolder(index) ? FolderAt(index).Folders : 0;

    /// <summary>Direct children, stored next to each other. Includes removed entries.</summary>
    public (int First, int Count) Children(int index)
    {
        if (!IsFolder(index))
            return (0, 0);
        ref var folder = ref FolderAt(index);
        return (folder.FirstChild, folder.ChildCount);
    }

    /// <summary>Everything below a folder at any depth, without the folder itself and without removed entries.</summary>
    public IEnumerable<int> Descendants(int folder)
    {
        var pending = new Stack<int>();
        pending.Push(folder);
        while (pending.TryPop(out var current))
        {
            var (first, count) = Children(current);
            for (var i = first; i < first + count; i++)
            {
                if (Has(i, EntryFlags.Removed))
                    continue;
                yield return i;
                if (IsFolder(i))
                    pending.Push(i);
            }
        }
    }

    /// <summary>Marks an entry and everything in it as deleted and takes it out of all totals.</summary>
    /// <remarks>shortcut: other names of a deleted hard link stay uncounted until the next scan.</remarks>
    public void Remove(int index)
    {
        if (index == Root)
            throw new ArgumentException("The scan root can't be removed.", nameof(index));
        if (Has(index, EntryFlags.Removed))
            return;

        for (var parent = Parent(index); parent >= 0; parent = Parent(parent))
            AddToFolder(ref FolderAt(parent), index, -1);
        foreach (var inside in Descendants(index).ToList())
            AddFlags(inside, EntryFlags.Removed);
        AddFlags(index, EntryFlags.Removed);
    }

    private void AddToFolder(ref Folder total, int index, int sign)
    {
        if (IsFolder(index))
        {
            ref var inner = ref FolderAt(index);
            total.Files += sign * inner.Files;
            total.Folders += sign * (inner.Folders + 1);
            total.Size += sign * inner.Size;
            total.Allocated += sign * inner.Allocated;
            return;
        }

        total.Files += sign;
        if (Has(index, EntryFlags.HardLinkCopy))
            return;
        ref var node = ref NodeAt(index);
        total.Size += sign * node.Size;
        total.Allocated += sign * node.Allocated;
    }

    private void Append(in NewEntry entry, int parent)
    {
        if (Count >> NodeBits == _nodes.Count)
            _nodes.Add(new Node[1 << NodeBits]);

        ref var node = ref _nodes[Count >> NodeBits][Count & ((1 << NodeBits) - 1)];
        node.Parent = parent;
        node.Modified = entry.Modified;
        node.Flags = entry.Flags & ~EntryFlags.WideName;
        if ((entry.Flags & EntryFlags.Folder) != 0)
        {
            if (_folderCount >> NodeBits == _folders.Count)
                _folders.Add(new Folder[1 << NodeBits]);
            node.Size = _folderCount++;
        }
        else
        {
            node.Size = entry.Size;
            node.Allocated = entry.Allocated;
        }

        StoreName(ref node, entry.Name);
        Count++;
    }

    // one byte per character when possible, else raw UTF-16: unlike UTF-8, this keeps invalid names intact
    private void StoreName(ref Node node, string name)
    {
        var wide = name.AsSpan().ContainsAnyExceptInRange('\0', '\u00FF');
        var length = name.Length * (wide ? 2 : 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, ushort.MaxValue, nameof(name));

        const int blockSize = 1 << NameBits;
        if (_nameEnd % blockSize + length > blockSize)
            _nameEnd = (_nameEnd / blockSize + 1) * blockSize;
        while (_names.Count <= _nameEnd / blockSize)
            _names.Add(new byte[blockSize]);

        var target = _names[(int)(_nameEnd / blockSize)].AsSpan((int)(_nameEnd % blockSize), length);
        if (wide)
            MemoryMarshal.AsBytes(name.AsSpan()).CopyTo(target);
        else
            Encoding.Latin1.GetBytes(name, target);

        if (wide)
            node.Flags |= EntryFlags.WideName;
        node.NameAt = _nameEnd;
        node.NameLength = (ushort)length;
        _nameEnd += length;
    }

    private ref Node NodeAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
        return ref _nodes[index >> NodeBits][index & ((1 << NodeBits) - 1)];
    }

    private ref Folder FolderAt(int index)
    {
        ref var node = ref NodeAt(index);
        if ((node.Flags & EntryFlags.Folder) == 0)
            throw new ArgumentException("This entry is not a folder.", nameof(index));
        return ref _folders[(int)(node.Size >> NodeBits)][(int)(node.Size & ((1 << NodeBits) - 1))];
    }
}
