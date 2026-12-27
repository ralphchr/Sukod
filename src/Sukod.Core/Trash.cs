namespace Sukod.Core;

/// <summary>
/// Finds files that were already deleted and are only kept for a while. They can be gone any time, so they never count
/// as a copy of another file.
/// </summary>
internal sealed class Trash(FileTree tree)
{
    private static readonly string[] Folders = ["$Recycle.Bin", "RECYCLER", ".Trash", ".Trashes"];

    // the scan can have started inside one, also through a link or a short name
    private readonly bool _coversAll = new[] { tree.RootPath, new DeletionRules(tree, new([], [])).RealRoot ?? "" }
        .Any(path => path.Split('\\', '/').Any(IsTrash));

    public bool Contains(int file) => IsLeaving(tree.Name(file)) || Covers(tree.Parent(file));

    /// <summary>True for a trash folder and for every folder inside one.</summary>
    public bool Covers(int folder)
    {
        for (; folder != FileTree.Root; folder = tree.Parent(folder))
        {
            if (IsTrash(tree.Name(folder)))
                return true;
        }

        return _coversAll;
    }

    private static bool IsTrash(string name) =>
        Folders.Contains(name, StringComparer.OrdinalIgnoreCase) || Starts(name, ".Trash-") || IsLeaving(name);

    /// <summary>True for names that Android gives to files it removes by itself.</summary>
    public static bool IsLeaving(string name) => Starts(name, ".trashed-") || Starts(name, ".pending-");

    private static bool Starts(string name, string start) => name.StartsWith(start, StringComparison.OrdinalIgnoreCase);
}
