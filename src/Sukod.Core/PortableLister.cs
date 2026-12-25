using System.IO.Enumeration;
using System.Runtime.Versioning;

namespace Sukod.Core;

/// <summary>Reads folders with the standard library only, so without sizes on disk and file ids.</summary>
/// <remarks>Not for Android: there, the library reports a file whose details can't be read as empty, without an error.</remarks>
[SupportedOSPlatform("windows")]
public sealed class PortableLister : IFileLister
{
    // recall on data access, recall on open and offline: opening any of these would start a download
    private const FileAttributes CloudOnly = (FileAttributes)0x400000 | (FileAttributes)0x40000 | FileAttributes.Offline;

    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        BufferSize = 1 << 16,
    };

    public bool ReportsSizeOnDisk => false;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var found = new Enumerator(ExactPath(folder), folder, issues);
        while (found.MoveNext())
        {
            entries.Add(found.Current);
            cancel.ThrowIfCancellationRequested();
        }
    }

    public Stream OpenRead(string path)
    {
        var exact = ExactPath(path);
        if ((File.GetAttributes(exact) & CloudOnly) != 0)
            throw new IOException("The content is only stored online.");
        return new FileStream(
            exact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
    }

    /// <summary>Stops Windows from changing names that end with a dot or space, and lifts its path length limit.</summary>
    private static string ExactPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        path = Path.IsPathFullyQualified(path) ? path.Replace('/', '\\') : Path.GetFullPath(path);
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private sealed class Enumerator(string exactFolder, string folder, List<ScanIssue> issues)
        : FileSystemEnumerator<NewEntry>(exactFolder, Everything)
    {
        protected override NewEntry TransformEntry(ref FileSystemEntry entry)
        {
            var attributes = entry.Attributes;
            var name = entry.FileName.ToString();
            var flags = EntryFlags.None;
            if (entry.IsDirectory)
                flags |= EntryFlags.Folder;
            if ((attributes & FileAttributes.Hidden) != 0)
                flags |= EntryFlags.Hidden;
            if ((attributes & FileAttributes.System) != 0)
                flags |= EntryFlags.System;
            if ((flags & (EntryFlags.Hidden | EntryFlags.System)) == (EntryFlags.Hidden | EntryFlags.System))
                flags |= EntryFlags.Protected;
            if ((attributes & CloudOnly) != 0)
                flags |= EntryFlags.CloudOnly;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                flags |= LinkFlags(ref entry, name);

            var size = entry.IsDirectory ? 0 : entry.Length;
            return new NewEntry(name, size, size, Modified(ref entry, name), flags);
        }

        private uint Modified(ref FileSystemEntry entry, string name)
        {
            try
            {
                return FileTree.ToSeconds(entry.LastWriteTimeUtc.UtcDateTime);
            }
            catch (ArgumentOutOfRangeException)
            {
                issues.Add(new ScanIssue(Path.Join(folder, name), IssueReason.ReadError, "The file has an invalid date."));
                return 0;
            }
        }

        // deduplicated and cloud files are reparse points too, but only links have a target
        private EntryFlags LinkFlags(ref FileSystemEntry entry, string name)
        {
            try
            {
                // unlike LinkTarget, this throws when the link can't be opened
                return entry.ToFileSystemInfo().ResolveLinkTarget(returnFinalTarget: false) is null ? EntryFlags.None : EntryFlags.Link;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // when in doubt it counts as a link, because following one could lead anywhere
                issues.Add(new ScanIssue(Path.Join(folder, name), ScanRun.ReasonOf(ex), ex.Message));
                return entry.IsDirectory ? EntryFlags.Link | EntryFlags.Unreadable : EntryFlags.Link;
            }
        }
    }
}
