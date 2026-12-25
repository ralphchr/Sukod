namespace Sukod.Core;

public static class ScanExporter
{
    /// <summary>One row per file and folder: path, type, sizes, date, flags. Followed by the unreadable items.</summary>
    public static Task WriteCsvAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        throw new NotImplementedException();

    public static Task WriteJsonAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        throw new NotImplementedException();
}

public static class SavedScans
{
    public const string Extension = ".sukod";

    public static Task SaveAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        throw new NotImplementedException();

    /// <summary>Throws <see cref="InvalidDataException"/> when the file is damaged or not a saved scan.</summary>
    public static Task<ScanResult> LoadAsync(Stream input, CancellationToken cancel) =>
        throw new NotImplementedException();
}

public enum ChangeKind
{
    Added,
    Removed,
    Grown,
    Shrunk,
}

public sealed record ScanChange(string Path, bool IsFolder, ChangeKind Kind, long OldSize, long NewSize)
{
    public long Difference => NewSize - OldSize;
}

public static class ScanComparison
{
    /// <summary>
    /// Changes between two scans of the same root, biggest difference first. Paths are relative to the root.
    /// </summary>
    public static IReadOnlyList<ScanChange> Compare(FileTree older, FileTree newer, CancellationToken cancel) =>
        throw new NotImplementedException();
}
