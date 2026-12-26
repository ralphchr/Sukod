namespace Sukod.Core;

/// <summary>Files with the same content, by index. Always two or more.</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<int> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

public enum DuplicateStage
{
    Sizes,
    PartialHash,
    FullHash,
}

public sealed record DuplicateProgress(DuplicateStage Stage, long FilesDone, long FilesTotal, long BytesRead);

/// <param name="Issues">Files that couldn't be compared, with the reason.</param>
/// <param name="Skipped">
/// Files that were never opened: cloud-only ones, because reading them would download them, view-only ones, because they
/// can't be deleted, and everything in the Recycle Bin or in the trash of a phone, because it can be gone any time.
/// </param>
public sealed record DuplicateResult(
    IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<ScanIssue> Issues, IReadOnlyList<int> Skipped, bool Cancelled);

public static class DuplicateFinder
{
    /// <summary>
    /// Matches size, then a partial hash, then a full hash. Groups come back with the most wasted space first.
    /// Hard links of one file are not duplicates. Empty files are left out because they waste no space.
    /// </summary>
    public static Task<DuplicateResult> FindAsync(
        FileTree tree, IFileLister reader, IProgress<DuplicateProgress>? progress, CancellationToken cancel) =>
        Workers.Start(() => new DuplicateRun(tree, reader, progress, cancel).Run());
}
