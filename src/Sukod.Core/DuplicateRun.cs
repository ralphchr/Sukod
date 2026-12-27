namespace Sukod.Core;

/// <summary>One running search for duplicates.</summary>
internal sealed class DuplicateRun(
    FileTree tree, IFileLister reader, IProgress<DuplicateProgress>? progress, CancellationToken cancel)
{
    // enough to keep an SSD busy without making a hard disk jump around too much
    private const int Threads = 4;

    private readonly Lock _gate = new();
    private readonly List<ScanIssue> _issues = [];
    private readonly List<int> _skipped = [];
    private readonly Trash _trash = new(tree);
    private DuplicateStage _stage;
    private long _done, _total, _bytesRead;
    private bool _cancelled;
    private bool _closed;

    public DuplicateResult Run()
    {
        _total = tree.FileCount(FileTree.Root);
        Report();
        var files = SameSizes();

        var groups = new List<DuplicateGroup>();
        var unsure = new List<int>();
        foreach (var alike in Match(DuplicateStage.PartialHash, files))
        {
            if (tree.Size(alike[0]) <= ContentHash.SmallFile)
                groups.Add(new DuplicateGroup(tree.Size(alike[0]), alike));
            else
                unsure.AddRange(alike);
        }

        // the biggest first, so stopping early still gives the most useful groups
        unsure.Sort((a, b) => tree.Size(b).CompareTo(tree.Size(a)));
        foreach (var same in Match(DuplicateStage.FullHash, unsure))
            groups.Add(new DuplicateGroup(tree.Size(same[0]), same));

        groups.Sort((a, b) => b.Wasted.CompareTo(a.Wasted));
        return new DuplicateResult(groups, _issues, _skipped, _cancelled);
    }

    /// <summary>Files that share their size with another one, in the order of the tree so neighbours are read together.</summary>
    private List<int> SameSizes()
    {
        var files = new List<int>();
        var (folder, isTrash) = (-1, false);
        var walk = new TreeWalk(tree, EntryFilter.Everything, FileTree.Root);
        while (walk.Next(out var index))
        {
            if ((index & 0xFFF) == 0 && cancel.IsCancellationRequested)
            {
                _cancelled = true;
                return [];
            }

            if (tree.Has(index, EntryFlags.Folder | EntryFlags.Link | EntryFlags.HardLinkCopy))
                continue;
            if (tree.HasUnknownSize(index))
                _issues.Add(new ScanIssue(tree.FullPath(index), IssueReason.ReadError, "Its size is unknown, so it can't be compared."));
            if (tree.Size(index) == 0)
                continue;
            if (tree.Has(index, EntryFlags.CloudOnly | EntryFlags.ViewOnly) || IsInTrash(index))
                _skipped.Add(index);
            else
                files.Add(index);
        }

        var counts = new Dictionary<long, int>();
        foreach (var index in files)
            counts[tree.Size(index)] = counts.GetValueOrDefault(tree.Size(index)) + 1;
        files.RemoveAll(index => counts[tree.Size(index)] == 1);
        return files;

        bool IsInTrash(int file)
        {
            // files of one folder come one after another
            if (tree.Parent(file) != folder)
                (folder, isTrash) = (tree.Parent(file), _trash.Covers(tree.Parent(file)));
            return isTrash || Trash.IsLeaving(tree.Name(file));
        }
    }

    /// <summary>Hashes the files and returns those with the same size and hash together.</summary>
    private IEnumerable<List<int>> Match(DuplicateStage stage, List<int> files)
    {
        lock (_gate)
            (_stage, _done, _total) = (stage, 0, files.Count);

        var hashes = new ContentHash?[files.Count];
        var next = -1;
        Workers.Run(Threads, Work, Report, cancel);
        Report();

        lock (_gate)
        {
            _cancelled |= _done < _total;
            _closed = _cancelled;
        }

        var seen = new Dictionary<(long, ContentHash), int>(hashes.Length);
        var groups = new Dictionary<(long, ContentHash), List<int>>();
        for (var i = 0; i < hashes.Length; i++)
        {
            if (hashes[i] is not { } hash)
                continue;
            var key = (tree.Size(files[i]), hash);
            if (seen.TryAdd(key, files[i]))
                continue;
            if (!groups.TryGetValue(key, out var group))
                groups[key] = group = [seen[key]];
            group.Add(files[i]);
        }

        return groups.Values;

        void Work()
        {
            var buffer = new byte[stage == DuplicateStage.PartialHash ? ContentHash.SmallFile : 1 << 20];
            int at;
            while (!cancel.IsCancellationRequested && (at = Interlocked.Increment(ref next)) < files.Count)
            {
                var path = tree.FullPath(files[at]);
                ContentHash? hash = null;
                ScanIssue? issue = null;
                try
                {
                    hash = ContentHash.Of(
                        reader, path, tree.Size(files[at]), stage == DuplicateStage.PartialHash, buffer,
                        got => Interlocked.Add(ref _bytesRead, got), cancel);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    issue = new ScanIssue(path, ScanRun.ReasonOf(ex), ex.Message);
                }

                lock (_gate)
                {
                    // the search already returned its result, so this one came too late
                    if (_closed)
                        return;
                    hashes[at] = hash;
                    if (issue is not null)
                        _issues.Add(issue);
                    _done++;
                }
            }
        }
    }

    private void Report()
    {
        if (progress is null)
            return;
        DuplicateProgress now;
        lock (_gate)
            now = new DuplicateProgress(_stage, _done, _total, Interlocked.Read(ref _bytesRead));
        progress.Report(now);
    }
}
