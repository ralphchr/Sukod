using System.Text;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>A disk in memory that can be scanned, read and deleted from. Names are relative to the root.</summary>
public sealed class FakeDisk : FakePlatform, IFileLister, IFileRemover
{
    public const string Root = @"X:\data";

    private readonly SortedDictionary<string, Item> _items = new(StringComparer.Ordinal);

    private sealed record Item(EntryFlags Flags, byte[] Content, uint Modified, UInt128 Id);

    /// <summary>Everything that was deleted, in order.</summary>
    public List<string> Log { get; } = [];

    public HashSet<string> NotRecyclable { get; } = [];

    /// <summary>Runs before each deletion. Can change the disk or throw.</summary>
    public Action<string>? BeforeDelete { get; set; }

    /// <summary>Runs when a file was opened for reading, which still sees the old content.</summary>
    public Action<string>? AfterOpen { get; set; }

    /// <summary>Runs with the folder's name before the folder, or one entry in it, is read.</summary>
    public Action<string>? BeforeRead { get; set; }

    /// <summary>Every folder that was listed as a whole.</summary>
    public List<string> Listed { get; } = [];

    public string[] Names => [.. _items.Keys];

    public void File(string name, string content = "x", EntryFlags flags = 0, uint modified = 1000, UInt128 id = default)
    {
        if (name.Contains('\\') && !_items.ContainsKey(Parent(name)))
            Folder(Parent(name));
        _items[name] = new Item(flags, Encoding.UTF8.GetBytes(content), modified, id);
    }

    public void Folder(string name, EntryFlags flags = 0, uint modified = 1000)
    {
        if (name.Contains('\\') && !_items.ContainsKey(Parent(name)))
            Folder(Parent(name));
        _items[name] = new Item(flags | EntryFlags.Folder, [], modified, 0);
    }

    public void Lose(string name)
    {
        foreach (var gone in _items.Keys.Where(key => key == name || key.StartsWith(name + @"\", StringComparison.Ordinal)).ToArray())
            _items.Remove(gone);
    }

    public async Task<FileTree> Scan() =>
        (await Scanner.ScanAsync(new ScanRequest(Root, AccessMode.Standard, this), null, CancellationToken.None)).Tree;

    public static int Find(FileTree tree, string name) =>
        Enumerable.Range(1, tree.Count - 1).Single(i => tree.FullPath(i) == $@"{Root}\{name}");

    private static string Parent(string name) => name.Contains('\\') ? name[..name.LastIndexOf('\\')] : "";

    private static string Relative(string path)
    {
        Assert.StartsWith(Root, path);
        return path[Root.Length..].TrimStart('\\');
    }

    bool IFileLister.ReportsSizeOnDisk => true;

    void IFileLister.List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        var parent = StartReading(folder, cancel);
        Listed.Add(parent);
        entries.AddRange(_items.Keys.Where(name => Parent(name) == parent).Select(Entry));
    }

    NewEntry? IFileLister.Read(string folder, string name, CancellationToken cancel)
    {
        var path = $@"{StartReading(folder, cancel)}\{name}".TrimStart('\\');
        return _items.ContainsKey(path) ? Entry(path) : null;
    }

    private string StartReading(string folder, CancellationToken cancel)
    {
        var name = Relative(folder);
        BeforeRead?.Invoke(name);
        cancel.ThrowIfCancellationRequested();
        return name == "" || _items.ContainsKey(name) ? name : throw new DirectoryNotFoundException(folder);
    }

    private NewEntry Entry(string name)
    {
        var item = _items[name];
        return new NewEntry(
            name[(name.LastIndexOf('\\') + 1)..], item.Content.Length, item.Content.Length * 10, item.Modified, item.Flags, item.Id);
    }

    Stream IFileLister.OpenRead(string path)
    {
        var stream = new MemoryStream(_items[Relative(path)].Content);
        AfterOpen?.Invoke(Relative(path));
        return stream;
    }

    bool IFileRemover.CanRecycle(string path) => !NotRecyclable.Contains(Relative(path));

    void IFileRemover.Recycle(string path)
    {
        var name = Relative(path);
        Assert.Contains(name, _items.Keys);
        Assert.DoesNotContain(name, NotRecyclable);
        BeforeDelete?.Invoke(name);
        Log.Add($"recycle {name}");
        Lose(name);
    }

    void IFileRemover.DeletePermanently(string path, in NewEntry expected)
    {
        var name = Relative(path);
        Assert.Contains(name, _items.Keys);
        BeforeDelete?.Invoke(name);
        var item = _items[name];
        var isFolder = item.Flags.HasFlag(EntryFlags.Folder);
        Assert.Equal(name.Split('\\')[^1], expected.Name);
        // the scan adds marks for hard links, which no disk has
        const EntryFlags marks = EntryFlags.HardLinked | EntryFlags.HardLinkCopy;
        if ((item.Flags, item.Content.Length, item.Id) != (expected.Flags & ~marks, expected.Size, expected.FileId)
            || (!isFolder && item.Modified != expected.Modified))
            throw new IOException("The item is not the expected one.");
        if (_items.Keys.Any(key => Parent(key) == name))
            throw new IOException("The folder is not empty.");
        Log.Add($"delete {name}");
        _items.Remove(name);
    }

    public override IFileRemover Remover => this;
}

/// <summary>Really deletes, but only inside one generated folder.</summary>
public sealed class DeleteOnlyIn(string folder) : FakePlatform, IFileRemover
{
    public override IFileRemover Remover => this;

    public bool CanRecycle(string path) => false;

    public void Recycle(string path) => throw new NotSupportedException();

    public void DeletePermanently(string path, in NewEntry expected)
    {
        Assert.StartsWith(folder + @"\", path);
        Assert.DoesNotContain("..", path);
        var exact = @"\\?\" + path;
        if (System.IO.File.GetAttributes(exact).HasFlag(FileAttributes.Directory))
            Directory.Delete(exact, recursive: false);
        else
            System.IO.File.Delete(exact);
    }
}

/// <summary>Only the parts of a platform that deleting needs.</summary>
public abstract class FakePlatform : IPlatform
{
    public ProtectedPaths ProtectedPaths { get; set; } = new([], []);

    public abstract IFileRemover Remover { get; }

    public string? StartupScanPath => null;

    public AccessState? AppUsageState => null;

    public string DataFolder => throw new NotSupportedException();

    public IFileLister CreateLister(AccessMode mode) => throw new NotSupportedException();

    public IReadOnlyList<AccessModeInfo> GetAccessModes() => throw new NotSupportedException();

    public Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath) => throw new NotSupportedException();

    public IReadOnlyList<ScanLocation> GetLocations(AccessMode mode) => throw new NotSupportedException();

    public DriveUsage? GetUsage(string path) => throw new NotSupportedException();

    public Task<AccessRequestResult> RequestAppUsageAsync() => throw new NotSupportedException();

    public Task<IReadOnlyList<AppUsage>> GetAppUsageAsync(CancellationToken cancel) => throw new NotSupportedException();
}
