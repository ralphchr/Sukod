namespace Sukod.Core;

/// <summary>Carries out one deletion plan, item by item.</summary>
internal sealed class DeletionRun(
    FileTree tree, DeletionPlan plan, IPlatform platform, IFileLister reader, bool allowPermanent,
    IReadOnlyList<DuplicateGroup>? duplicates, CancellationToken cancel)
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    private readonly DeletionRules _rules = new(tree, platform.ProtectedPaths);
    private readonly HashSet<int> _items = [.. plan.Items];
    private readonly HashSet<int> _permanentItems = [.. plan.PermanentItems];
    private readonly Dictionary<int, DuplicateGroup> _groups = (duplicates ?? [])
        .SelectMany(group => group.Files, (group, file) => (group, file)).ToDictionary(pair => pair.file, pair => pair.group);
    private readonly Dictionary<int, ContentHash> _keptHashes = [];
    // for every duplicate in the current item, the copy that has to stay
    private readonly Dictionary<int, int> _keptCopies = [];
    private readonly Dictionary<int, UInt128> _folderIds = [];
    private readonly List<int> _gone = [];
    private readonly List<ScanIssue> _failed = [];
    private Dictionary<(long, long, DateTime?), LinkedFile>? _linkedFiles;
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

    /// <summary>The entry as the scan saw it, with its file id from now. Throws when it is gone or changed.</summary>
    private NewEntry Expect(int index, NewEntry? current)
    {
        if (current is not { } now)
            throw new FileNotFoundException($"{tree.FullPath(index)} is no longer there.");

        // a folder's own date changes whenever something in it is deleted
        var modified = tree.Modified(index) is { } date ? FileTree.ToSeconds(date) : 0;
        if ((tree.Flags(index) & Kind) != (now.Flags & Kind)
            || (!tree.IsFolder(index) && (tree.Size(index) != now.Size || modified != now.Modified)))
            throw new IOException($"{tree.FullPath(index)} changed since the scan.");
        if (IsRealFolder(index))
            _folderIds[index] = now.FileId;
        return new NewEntry(tree.Name(index), tree.Size(index), tree.Allocated(index), modified, tree.Flags(index), now.FileId);
    }

    private void CheckContent(int folder)
    {
        var found = List(folder, cancel);
        foreach (var child in Remaining(folder))
        {
            Expect(child, found.Remove(tree.Name(child), out var now) ? now : null);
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
                    DeleteForGood(child, Expect(child, found.TryGetValue(tree.Name(child), out var now) ? now : null));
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
                // its size is 0 on disk, whatever the scan added up
                DeleteForGood(folder, new NewEntry(tree.Name(folder), 0, 0, 0, tree.Flags(folder), _folderIds[folder]));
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
            // one file can show up under two paths, and then deleting one deletes "both"
            var copies = group.Files.Where(IsKept).Select(copy => (Index: copy, Id: IdIfSame(copy, hash)))
                .Where(copy => copy.Id is { } other && (other == 0 || other != id)).ToArray();
            if (copies.Length == 0)
                throw new IOException($"No identical copy of {tree.FullPath(file)} would be left.");
            var proven = Array.FindIndex(copies, copy => id != 0 && copy.Id != 0);
            // without ids only one can go at a time, so that the kept copy can be checked in between
            if (proven < 0 && !unproven.Add(group))
                throw new IOException($"Several copies like {tree.FullPath(file)} would go at once, and they may be the only ones.");
            _keptCopies[file] = copies[Math.Max(proven, 0)].Index;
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

    private bool IsKept(int file) =>
        !tree.Has(file, EntryFlags.Removed) && Deletion.SelectedAround(tree, file, _items) < 0;

    private ContentHash Hash(int file) =>
        ContentHash.Of(reader, tree.FullPath(file), tree.Size(file), endsOnly: false, new byte[1 << 20], null, cancel);

    private void Count(int index, bool recycled)
    {
        foreach (var file in tree.IsFolder(index) ? tree.Descendants(index) : [index])
        {
            if (tree.IsFolder(file))
                continue;
            var size = tree.Allocated(file);
            var inBin = recycled;
            if (tree.Has(file, EntryFlags.HardLinked | EntryFlags.HardLinkCopy))
            {
                _linkedFiles ??= FindLinkedFiles();
                var linked = _linkedFiles[LinkKey(file)];
                linked.NamesLeft--;
                // a name in the Recycle Bin keeps the file alive
                inBin = linked.Recycled |= recycled;
                size *= linked.CountGone();
            }

            if (inBin)
                _recycled += size;
            else
                _freed += size;
        }

        tree.Remove(index);
        _gone.Add(index);
    }

    /// <remarks>
    /// The tree doesn't know which names belong together, but names of one file always share size and date.
    /// Files that share both by chance are counted late rather than too early.
    /// </remarks>
    private Dictionary<(long, long, DateTime?), LinkedFile> FindLinkedFiles()
    {
        var all = new Dictionary<(long, long, DateTime?), LinkedFile>();
        for (var i = 1; i < tree.Count; i++)
        {
            if (!tree.Has(i, EntryFlags.HardLinked | EntryFlags.HardLinkCopy))
                continue;
            if (!all.TryGetValue(LinkKey(i), out var linked))
                all[LinkKey(i)] = linked = new LinkedFile();
            if (tree.Has(i, EntryFlags.HardLinked))
                linked.Files++;
            if (!tree.Has(i, EntryFlags.Removed))
                linked.NamesLeft++;
        }

        // files that were already gone before this deletion
        foreach (var linked in all.Values)
            linked.CountGone();
        return all;
    }

    private (long, long, DateTime?) LinkKey(int file) => (tree.Size(file), tree.Allocated(file), tree.Modified(file));

    private sealed class LinkedFile
    {
        public int Files;
        public int NamesLeft;
        public bool Recycled;
        private int _counted;

        /// <summary>Number of files that lost their last name since the previous call.</summary>
        public int CountGone()
        {
            // with fewer names than files left, at least the difference must be gone
            var gone = Math.Max(0, Files - NamesLeft);
            var more = gone - _counted;
            _counted = gone;
            return more;
        }
    }
}
