using Avalonia.Platform.Storage;
using Sukod.Core;

namespace Sukod.UI;

/// <summary>Finds the real path of a folder chosen in the system's own window.</summary>
public static class PickedFolder
{
    private const string AndroidStorage = "com.android.externalstorage.documents";

    /// <summary>Null when the folder isn't stored on this device, for example in an online drive.</summary>
    public static string? PathOf(IStorageFolder folder, IEnumerable<ScanLocation> locations) =>
        folder.TryGetLocalPath() ?? AndroidPath(folder.Path, locations);

    /// <summary>
    /// Android names a volume and a path inside it: ".../tree/primary%3AMusic" is the folder Music of the internal
    /// storage, and ".../tree/1A2B-3C4D%3A" is a whole SD card.
    /// </summary>
    private static string? AndroidPath(Uri uri, IEnumerable<ScanLocation> locations)
    {
        if (uri.Scheme != "content" || uri.Host != AndroidStorage)
            return null;
        var id = Uri.UnescapeDataString(uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..]);
        if (id.Split(':', 2) is not [var volume, var inside])
            return null;
        var root = locations.FirstOrDefault(place => volume == "primary"
            ? place.Kind == LocationKind.InternalStorage
            : place.Path.EndsWith("/" + volume, StringComparison.OrdinalIgnoreCase))?.Path;
        return root is null || inside.Length == 0 ? root : $"{root}/{inside}";
    }
}
