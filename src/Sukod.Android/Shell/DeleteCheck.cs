using Sukod.Core;

namespace Sukod.Droid.Shell;

/// <summary>The last look at an entry before it is deleted. Plain rules, so they can be tested without a phone.</summary>
internal static class DeleteCheck
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    /// <param name="look">Reads the entry as it is now.</param>
    /// <param name="onCard">
    /// Memory cards give a file a new number once it leaves memory. There, a wrong number only leads to a second look,
    /// which has to find exactly the same as the first. Elsewhere, it means that this is another file.
    /// </param>
    public static bool IsUnchanged(in NewEntry expected, Func<NewEntry> look, bool onCard)
    {
        var found = look();
        var isFolder = (found.Flags & EntryFlags.Folder) != 0;
        if ((found.Flags & Kind) != (expected.Flags & Kind)
            || (!isFolder && (found.Size, found.Modified) != (expected.Size, expected.Modified)))
            return false;
        return expected.FileId == 0 || found.FileId == expected.FileId || (onCard && look() == found);
    }
}
