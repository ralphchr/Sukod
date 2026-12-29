namespace Sukod.Core;

/// <summary>Carries out one deletion plan, item by item.</summary>
internal sealed class DeletionRun(
    FileTree tree, DeletionPlan plan, IPlatform platform, IFileLister reader, bool allowPermanent,
    IReadOnlyList<DuplicateGroup>? duplicates, CancellationToken cancel)
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    private readonly DeletionRules _rules = new(tree, platform.ProtectedPaths);
    private readonly Trash _trash = new(tree);
    private readonly HashSet<int> _items = [.. plan.Items];
    private readonly HashSet<int> _permanentItems = [.. plan.PermanentItems];
    private readonly Dictionary<int, DuplicateGroup> _groups = (duplicates ?? [])
        .SelectMany(group => group.Files, (group, file) => (group, file)).ToDictionary(pair => pair.file, pair => pair.group);
    private readonly Dictionary<DuplicateGroup, (int[] Copies, bool IsWithoutPrograms)> _left = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, ContentHash> _keptHashes = [];
    // for every duplicate in the current item, the copy that has to stay
    private readonly Dictionary<int, int> _keptCopies = [];
    private readonly List<int> _gone = [];
    private readonly List<ScanIssue> _failed = [];
    private LinkedFiles? _linkedFiles;
    private long _freed, _recycled;

    public DeletionReport Run()
    {
        var cancelled = false;
        foreach (var item in plan.Items)
        {
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            if (tree.Has(item, EntryFlags.Removed))
                continue;
            try
            {
                Delete(item);
            }
            catch (Exception ex) when (IsCancel(ex))
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                Fail(item, ex);
            }
        }

        // what is inside a deleted folder went with it
        var deleted = _gone.Where(index => !tree.Has(tree.Parent(index), EntryFlags.Removed)).ToArray();
        return new DeletionReport(deleted, _failed, _freed, _recycled, cancelled);
    }

    private bool IsCancel(Exception error) => error is OperationCanceledException && cancel.IsCancellationRequested;

    private void Delete(int item)
    {
        if (_rules.Check(item) != DeletionBlock.None)
            throw new UnauthorizedAccessException("This item is protected.");

        var path = tree.FullPath(item);
        var recycle = platform.Remover.CanRecycle(path);
        // the user only agreed to lose the items that the plan listed as permanent
        if (!recycle && !(allowPermanent && _permanentItems.Contains(item)))
            throw new IOException("It can't go to the Recycle Bin.");

        // comparing content can take long, so it comes before the last look at everything
        FindKeptCopies(item);
        var expected = Expect(item);
        var folders = KnownFolders(item);
        foreach (var folder in folders)
            CheckContent(folder);

        try
        {
            if (recycle)
                Recycle(item, path, folders);
            else if (folders.Count == 0)
                DeleteForGood(item, expected);
            else
                DeleteFolderForGood(folders);
        }
        finally
        {
            // a copy that is gone while its duplicate is still there was not lost here
            var deleted = _keptCopies.Where(pair => tree.Has(pair.Key, EntryFlags.Removed)).Select(pair => pair.Value);
            foreach (var copy in deleted.Distinct().ToArray())
                CheckStillThere(copy);
        }
    }

    /// <summary>The folder and all folders in it, parents first. Nothing for files and links.</summary>
    private List<int> KnownFolders(int item)
    {
        var folders = new List<int>();
        if (!IsRealFolder(item))
            return folders;
        folders.Add(item);
        var walk = new TreeWalk(tree, EntryFilter.Everything, item);
        while (walk.Next(out var index))
        {
            if (IsRealFolder(index))
                folders.Add(index);
        }

        return folders;
    }

    private bool IsRealFolder(int index) => (tree.Flags(index) & Kind) == EntryFlags.Folder;

    private Dictionary<string, NewEntry> List(int folder, CancellationToken token)
    {
        CheckInPlace(folder);
        var path = tree.FullPath(folder);
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        reader.List(path, entries, issues, token);
        if (issues.Exists(issue => issue.Path == path))
            throw new IOException($"The content of {path} can't be read in full.");
        return entries.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
    }

    /// <summary>The entry as it is now, or null when it is gone. Throws when that can't be checked.</summary>
    private NewEntry? Read(int index, CancellationToken token)
    {
        var folder = tree.Parent(index);
        CheckInPlace(folder);
        return reader.Read(tree.FullPath(folder), tree.Name(index), token);
    }

    private void CheckInPlace(int folder)
    {
        if (!_rules.IsInPlace(folder))
            throw new IOException($"{tree.FullPath(folder)} was replaced by a link since the scan.");
    }

    private NewEntry Expect(int index) => Expect(index, Read(index, cancel));

    /// <summary>
    /// The same from a folder's listing. That can have old details, when a file was changed through another of its names,
    /// so the file itself is asked before it counts as changed.
    /// </summary>
    private NewEntry Expect(int index, Dictionary<string, NewEntry> found)
    {
        if (!found.Remove(tree.Name(index), out var listed))
            return Expect(index, null as NewEntry?);
        return Expect(index, IsAsScanned(index, listed) ? listed : Read(index, cancel));
    }

    /// <summary>The entry as the scan saw it, with its file id from now. Throws when it is gone or changed.</summary>
    private NewEntry Expect(int index, NewEntry? current)
    {
        if (current is not { } now)
            throw new FileNotFoundException($"{tree.FullPath(index)} is no longer there.");

        if (!IsAsScanned(index, now))
            throw new IOException($"{tree.FullPath(index)} changed since the scan. Scan again first.");
        return new NewEntry(
            tree.Name(index), tree.Size(index), tree.Allocated(index), Modified(index), tree.Flags(index), now.FileId);
    }

    // a folder's own date changes whenever something in it is deleted
    private bool IsAsScanned(int index, in NewEntry now) =>
        (tree.Flags(index) & Kind) == (now.Flags & Kind)
        && (tree.IsFolder(index) || (tree.Size(index), Modified(index)) == (now.Size, now.Modified));

    private uint Modified(int index) => tree.Modified(index) is { } date ? FileTree.ToSeconds(date) : 0;

    private void CheckContent(int folder)
    {
        var found = List(folder, cancel);
        foreach (var child in Remaining(folder))
        {
            Expect(child, found);
        }

        if (found.Count > 0)
            throw new IOException($"{found.Keys.First()} in {tree.FullPath(folder)} is new since the scan.");
    }

    private IEnumerable<int> Remaining(int folder)
    {
        var (first, count) = tree.Children(folder);
        for (var i = first; i < first + count; i++)
        {
            if (!tree.Has(i, EntryFlags.Removed))
                yield return i;
        }
    }

    private void Recycle(int item, string path, List<int> folders)
    {
        foreach (var copy in _keptCopies.Values.Distinct())
            Expect(copy);
        Exception? error = null;
        try
        {
            platform.Remover.Recycle(path);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        // moving a folder can stop halfway, so look at what is really gone
        var gone = FindGone(item, folders, ifUnknown: error is null);
        foreach (var index in gone)
            Count(index, recycled: error is null);
        if (error is null)
        {
            if (!tree.Has(item, EntryFlags.Removed))
                Fail(item, new IOException("It is still there."));
            return;
        }

        // after an error nothing proves that something reached the bin, so never promise that it can be restored
        var lost = gone.Count == 0 ? "" : gone[0] == item ? "It is gone, but not in the Recycle Bin. "
            : "Parts of it are gone, but not in the Recycle Bin. ";
        Fail(item, error, lost);
    }

    private List<int> FindGone(int item, List<int> folders, bool ifUnknown)
    {
        var gone = new HashSet<int>();
        if (IsGone(item) ?? ifUnknown)
            return [item];
        foreach (var folder in folders)
        {
            if (gone.Contains(tree.Parent(folder)))
                gone.Add(folder);
            if (gone.Contains(folder))
                continue;
            if (TryList(folder) is { } found)
                gone.UnionWith(Remaining(folder).Where(child => !found.ContainsKey(tree.Name(child))));
        }

        return gone.Where(index => !gone.Contains(tree.Parent(index))).ToList();
    }

    // the report has to be right also after a cancel, so these two can't be cancelled

    /// <summary>Null when it can't be checked.</summary>
    private bool? IsGone(int index)
    {
        try
        {
            return Read(index, CancellationToken.None) is null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Dictionary<string, NewEntry>? TryList(int folder)
    {
        try
        {
            return List(folder, CancellationToken.None);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Deletes only what the scan knows, deepest first. Anything else keeps its folder alive.</summary>
    private void DeleteFolderForGood(List<int> folders)
    {
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            var folder = folders[i];
            var found = List(folder, cancel);
            var emptied = true;
            foreach (var child in Remaining(folder))
            {
                cancel.ThrowIfCancellationRequested();
                if (IsRealFolder(child))
                {
                    // its own problem is already in the report
                    emptied = false;
                    continue;
                }

                try
                {
                    DeleteForGood(child, Expect(child, found));
                }
                catch (Exception ex) when (!IsCancel(ex))
                {
                    Fail(child, ex);
                    emptied = false;
                }
            }

            if (!emptied)
                continue;
            try
            {
                // Its size is 0 on disk, whatever the scan added up. No file id, because FAT and exFAT number a folder
                // anew once it leaves memory, and only an empty folder can be deleted here anyway.
                DeleteForGood(folder, new NewEntry(tree.Name(folder), 0, 0, 0, tree.Flags(folder)));
            }
            catch (Exception ex) when (!IsCancel(ex))
            {
                Fail(folder, ex);
            }
        }
    }

    private void DeleteForGood(int index, in NewEntry expected)
    {
        if (_keptCopies.TryGetValue(index, out var copy))
            Expect(copy);
        platform.Remover.DeletePermanently(tree.FullPath(index), expected);
        Count(index, recycled: false);
    }

    private void Fail(int index, Exception error, string lost = "") =>
        _failed.Add(new ScanIssue(tree.FullPath(index), ScanRun.ReasonOf(error), lost + error.Message));

    /// <summary>
    /// Throws unless every duplicate in this item has an identical copy that stays, and remembers which one.
    /// </summary>
    private void FindKeptCopies(int item)
    {
        _keptCopies.Clear();
        if (_groups.Count == 0)
            return;

        var unproven = new HashSet<DuplicateGroup>(ReferenceEqualityComparer.Instance);
        foreach (var file in tree.IsFolder(item) ? tree.Descendants(item) : [item])
        {
            if (!_groups.TryGetValue(file, out var group))
                continue;
            var id = Expect(file).FileId;
            var hash = Hash(file);
            var (left, isWithoutPrograms) = LeftOf(group);
            var (kept, isProven) = (-1, false);
            foreach (var copy in left)
            {
                // one file can show up under two paths, and then deleting one deletes "both"
                if (tree.Has(copy, EntryFlags.Removed) || IdIfSame(copy, hash) is not { } other || (other != 0 && other == id))
                    continue;
                isProven = id != 0 && other != 0;
                if (kept < 0 || isProven)
                    kept = copy;
                // looking at all of them for every file would take minutes for a thousand copies
                if (isProven || id == 0)
                    break;
            }

            if (kept < 0)
                throw new IOException($"No identical copy of {tree.FullPath(file)} would be left{(isWithoutPrograms ? " outside program and system folders" : "")}.");
            // without ids only one can go at a time, so that the kept copy can be checked in between
            if (!isProven && !unproven.Add(group))
                throw new IOException($"Several copies like {tree.FullPath(file)} would go at once, and they may be the only ones.");
            _keptCopies[file] = kept;
        }

        // the file id, or null when this isn't an unchanged, identical copy
        UInt128? IdIfSame(int copy, ContentHash hash)
        {
            try
            {
                var id = Expect(copy).FileId;
                if (!_keptHashes.TryGetValue(copy, out var known))
                    _keptHashes[copy] = known = Hash(copy);
                return known == hash ? id : null;
            }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The copies that the user left, decided once before the first one goes, so one that is lost on the way still counts.
    /// What can vanish by itself is only enough when the user left nothing else.
    /// </summary>
    private (int[] Copies, bool IsWithoutPrograms) LeftOf(DuplicateGroup group)
    {
        if (_left.TryGetValue(group, out var known))
            return known;
        var left = group.Files.Where(file => !tree.Has(file, EntryFlags.Removed | EntryFlags.ViewOnly)
            && Deletion.SelectedAround(tree, file, _items) < 0 && !_trash.Contains(file)).ToArray();
        var safe = Array.FindAll(left, file => !_rules.CanVanish(file));
        return _left[group] = safe.Length > 0 ? (safe, safe.Length < left.Length) : (left, false);
    }

    private void CheckStillThere(int copy)
    {
        var gone = IsGone(copy);
        if (gone is null)
            Fail(copy, new IOException("This copy was kept, but it can't be checked whether it is still there."));
        if (gone is not true)
            return;
        Fail(copy, new FileNotFoundException("It went together with its duplicate, so both were the same file."));
        tree.Remove(copy);
        _gone.Add(copy);
    }

    private ContentHash Hash(int file) =>
        ContentHash.Of(reader, tree.FullPath(file), tree.Size(file), endsOnly: false, new byte[1 << 20], null, cancel);

    private void Count(int index, bool recycled)
    {
        foreach (var file in tree.IsFolder(index) ? tree.Descendants(index) : [index])
        {
            if (tree.IsFolder(file))
                continue;
            var (size, inBin) = (tree.Allocated(file), recycled);
            if (LinkedFiles.IsLinked(tree, file))
            {
                (var gone, inBin) = (_linkedFiles ??= new LinkedFiles(tree)).Lose(file, recycled);
                size *= gone;
            }

            if (inBin)
                _recycled += size;
            else
                _freed += size;
        }

        tree.Remove(index);
        _gone.Add(index);
    }
}
