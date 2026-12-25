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
/// <param name="CloudOnlySkipped">Cloud-only files that weren't compared, because reading them would download them.</param>
public sealed record DuplicateResult(
    IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<ScanIssue> Issues, int CloudOnlySkipped, bool Cancelled);

public static class DuplicateFinder
{
    /// <summary>
    /// Matches size, then a partial hash, then a full hash. Groups come back with the most wasted space first.
    /// Hard links of one file are not duplicates. Empty files are left out because they waste no space.
    /// </summary>
    public static Task<DuplicateResult> FindAsync(
        FileTree tree, IFileLister reader, IProgress<DuplicateProgress>? progress, CancellationToken cancel) =>
        Task.Run(() => new DuplicateRun(tree, reader, progress, cancel).RunAsync(), CancellationToken.None);
}
