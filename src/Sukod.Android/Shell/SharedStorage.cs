using System.Text.RegularExpressions;

namespace Sukod.Droid.Shell;

/// <summary>What Android's shared storage paths mean. Plain rules, so they can be tested without a phone.</summary>
internal static partial class SharedStorage
{
    /// <summary>True for Android/data and Android/obb, where the system leaves out other apps' folders without an error.</summary>
    public static bool IsPrivate(string folder) => Private().IsMatch(folder);

    /// <summary>True for those folders and for everything in them.</summary>
    public static bool IsInPrivate(string folder) => InPrivate().IsMatch(folder);

    /// <summary>True for everything that needs "All files access" to be seen in full.</summary>
    public static bool Contains(string path) => Shared().IsMatch(path);

    /// <summary>True for memory cards and USB drives, which Android only mounts with FAT or exFAT.</summary>
    public static bool IsOnCard(string path) => Card().IsMatch(path);

    private const string Folders = @"^/(sdcard|storage/(emulated/[0-9]+|self/primary|[^/]+))/Android/(data|obb)";

    [GeneratedRegex(@"^/storage/(?!emulated/|self/)[^/]+/", RegexOptions.IgnoreCase)]
    private static partial Regex Card();

    [GeneratedRegex(Folders + @"/?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Private();

    [GeneratedRegex(Folders + @"(/|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex InPrivate();

    [GeneratedRegex(@"^/(sdcard|storage)(/|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex Shared();
}
