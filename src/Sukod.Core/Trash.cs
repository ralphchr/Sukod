namespace Sukod.Core;

/// <summary>
/// Finds files that were already deleted and are only kept for a while. They can be gone any time, so they never count
/// as a copy of another file.
/// </summary>
internal static class Trash
{
    private static readonly string[] Folders = ["$Recycle.Bin", "RECYCLER", ".Trash", ".Trashes"];

    public static bool Contains(FileTree tree, int file) => IsLeaving(tree.Name(file)) || Covers(tree, tree.Parent(file));

    /// <summary>True for a trash folder and for every folder inside one.</summary>
    public static bool Covers(FileTree tree, int folder)
    {
        for (; folder != FileTree.Root; folder = tree.Parent(folder))
        {
            if (IsTrash(tree.Name(folder)))
                return true;
        }

        // the scan can have started inside one
        return tree.RootPath.Split('\\', '/').Any(IsTrash);
    }

    private static bool IsTrash(string name) =>
        Folders.Contains(name, StringComparer.OrdinalIgnoreCase) || Starts(name, ".Trash-") || IsLeaving(name);

    /// <summary>True for names that Android gives to files it removes by itself.</summary>
    public static bool IsLeaving(string name) => Starts(name, ".trashed-") || Starts(name, ".pending-");

    private static bool Starts(string name, string start) => name.StartsWith(start, StringComparison.OrdinalIgnoreCase);
}
