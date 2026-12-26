using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Sukod.Core;

namespace Sukod.Droid.Shell;

/// <summary>
/// Lists folders through Shizuku or root where the app itself has no access. Everything found that way is view only:
/// the app can't delete it and never reads what is in the files.
/// </summary>
/// <param name="open">Starts another copy of the listing program. May take a while and throws when access is gone.</param>
/// <param name="own">Lists what the app can reach itself, or null when it can't see all files in shared storage.</param>
internal sealed partial class ShellLister(Func<ShellSession> open, IFileLister? own) : IFileLister
{
    // shortcut: starts two processes per folder, about 5 ms on the emulator. A helper program of our own would be faster.
    private readonly ConcurrentBag<(ShellSession Session, MountTable Mounts)> _idle = [];

    public bool ReportsSizeOnDisk => true;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!folder.StartsWith('/') || folder.Contains('\0'))
            throw new ArgumentException("This is not a full path.", nameof(folder));
        if (IsOwn(folder))
        {
            own!.List(folder, entries, issues, cancel);
            return;
        }

        if (!_idle.TryTake(out var shell))
            shell = Start();
        var first = entries.Count;
        string errors;
        try
        {
            errors = shell.Session.List(folder, entries, cancel);
        }
        catch
        {
            // the rest of the answer would be taken for the next one
            shell.Session.Dispose();
            throw;
        }
        finally
        {
            // entries are kept after an error as well
            LeaveOut(shell.Mounts, folder, CollectionsMarshal.AsSpan(entries)[first..], issues);
        }

        _idle.Add(shell);
        if (errors.Length == 0)
            return;
        var failure = Failure(errors);
        if (!AboutEntry().IsMatch(errors))
            throw failure;
        issues.Add(new ScanIssue(
            folder,
            failure is UnauthorizedAccessException ? IssueReason.AccessDenied
            : failure is DirectoryNotFoundException ? IssueReason.Vanished
            : IssueReason.ReadError,
            errors));
    }

    private (ShellSession, MountTable) Start()
    {
        var session = open();
        try
        {
            return (session, new MountTable(session.ReadMounts()));
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static void LeaveOut(MountTable mounts, string folder, Span<NewEntry> entries, List<ScanIssue> issues)
    {
        // shared storage is made of mounts itself, and a scan of the whole device never gets there
        if (SharedStorage.Contains(folder) || !mounts.HasMountsIn(folder))
            return;
        foreach (ref var entry in entries)
        {
            if (mounts.WhySkipped(folder, entry.Name) is not { } reason)
                continue;
            entry = entry with { Size = 0, Allocated = 0, Flags = entry.Flags | EntryFlags.Link };
            issues.Add(new ScanIssue($"{folder.TrimEnd('/')}/{entry.Name}", IssueReason.LeftOut, reason));
        }
    }

    public NewEntry? Read(string folder, string name, CancellationToken cancel)
    {
        if (IsOwn(folder))
            return own!.Read(folder, name, cancel);
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        List(folder, entries, issues, cancel);
        if (issues.Find(issue => issue.Path == folder) is { } problem)
            throw new IOException(problem.Detail);
        var index = entries.FindIndex(entry => entry.Name == name);
        return index < 0 ? null : entries[index];
    }

    public Stream OpenRead(string path) =>
        IsOwn(path) ? own!.OpenRead(path)
        // not UnauthorizedAccessException, because the list would then only say "Access denied"
        : throw new IOException("With this access Sukod looks at names and sizes, but never into files.");

    private bool IsOwn(string path) => own is not null && SharedStorage.Contains(path) && !SharedStorage.IsInPrivate(path);

    private static Exception Failure(string errors)
    {
        var text = errors.TrimEnd();
        return text.EndsWith("Permission denied") || text.EndsWith("Operation not permitted") ? new UnauthorizedAccessException(text)
            : text.EndsWith("No such file or directory") ? new DirectoryNotFoundException(text)
            : new IOException(text);
    }

    /// <summary>Errors about the folder itself name it as "." or come from the shell.</summary>
    [GeneratedRegex(@"^(find|stat): '?\./")]
    private static partial Regex AboutEntry();
}
