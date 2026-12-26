using Sukod.Core;

namespace Sukod.UI;

/// <summary>The scan whose results are on screen.</summary>
/// <param name="savedAt">When it was saved, or null for a scan that was just made.</param>
public sealed class OpenScan(ScanResult result, string name, DateTimeOffset? savedAt = null)
{
    private HashSet<int>? _incomplete;

    public ScanResult Result { get; } = result;

    public FileTree Tree => Result.Tree;

    public string Name { get; } = name;

    public DateTimeOffset? SavedAt { get; } = savedAt;

    /// <summary>Paths of a scan from another system mean nothing here.</summary>
    public bool IsFromThisSystem => Tree.Separator == Path.DirectorySeparatorChar;

    /// <summary>The folder that all pages show, so changing the page keeps the place.</summary>
    public int Folder { get; private set; } = FileTree.Root;

    /// <summary>The marked entry inside <see cref="Folder"/>, if any.</summary>
    public int? Selected { get; private set; }

    /// <summary>
    /// True when the size is unknown, or when that of anything inside is, however deep. The number is then only the
    /// least it can be, and has to be shown that way.
    /// </summary>
    public bool IsIncomplete(int index) => (_incomplete ??= FindIncomplete()).Contains(index);

    public string SizeText(int index) => Texts.Size(Tree.Size(index), IsIncomplete(index));

    /// <summary>Raised on the UI thread after files were deleted.</summary>
    public event Action? Changed;

    public void LookAt(int folder, int? selected = null) => (Folder, Selected) = (folder, selected);

    public void ReportChange()
    {
        while (Tree.Has(Folder, EntryFlags.Removed))
            Folder = Tree.Parent(Folder);
        if (Selected is { } entry && Tree.Has(entry, EntryFlags.Removed))
            Selected = null;
        _incomplete = null;
        Changed?.Invoke();
    }

    private HashSet<int> FindIncomplete()
    {
        var all = new HashSet<int>();
        for (var i = 0; i < Tree.Count; i++)
        {
            if (Tree.Has(i, EntryFlags.Removed) || !(Tree.Has(i, EntryFlags.Unreadable) || IsUnknownFile(i)))
                continue;
            for (var at = i; at >= 0 && all.Add(at); at = Tree.Parent(at))
            {
            }
        }

        return all;
    }

    /// <summary>A file whose details couldn't be read is listed without a size and a date.</summary>
    private bool IsUnknownFile(int index) =>
        !Tree.Has(index, EntryFlags.Folder | EntryFlags.Link) && Tree.Size(index) == 0 && Tree.Modified(index) is null;
}
