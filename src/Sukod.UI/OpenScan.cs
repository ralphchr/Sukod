using Sukod.Core;

namespace Sukod.UI;

/// <summary>The scan whose results are on screen.</summary>
/// <param name="savedAt">When it was saved, or null for a scan that was just made.</param>
public sealed class OpenScan(ScanResult result, string name, DateTimeOffset? savedAt = null)
{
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

    /// <summary>Raised on the UI thread after files were deleted.</summary>
    public event Action? Changed;

    public void LookAt(int folder, int? selected = null) => (Folder, Selected) = (folder, selected);

    public void ReportChange()
    {
        while (Tree.Has(Folder, EntryFlags.Removed))
            Folder = Tree.Parent(Folder);
        if (Selected is { } entry && Tree.Has(entry, EntryFlags.Removed))
            Selected = null;
        Changed?.Invoke();
    }
}
