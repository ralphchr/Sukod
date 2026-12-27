using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sukod.Core;

/// <summary>Writes a scan as a table or as JSON, one entry at a time.</summary>
internal static class ExportWriters
{
    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string Incomplete = "At least, not everything inside could be read";

    public static void WriteCsv(ScanResult scan, Stream output, CancellationToken cancel)
    {
        // spreadsheets only recognise UTF-8 with these first bytes
        using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 1 << 16, leaveOpen: true);
        Row("Path", "Type", "Size", "Size on disk", "Modified", "Flags", "Details");

        var tree = scan.Tree;
        var incomplete = tree.FindIncomplete();
        var leftOut = scan.Issues.Count(issue => issue.Reason == IssueReason.LeftOut);
        Row(
            tree.RootPath, "Scan", Number(tree.Size(FileTree.Root)), OnDisk(FileTree.Root), Date(scan.StartedAt.UtcDateTime), "",
            $"Access: {scan.Mode}. Limited: {YesNo(scan.IsLimited)}. Stopped early: {YesNo(scan.Cancelled)}. Unreadable items: {Number(scan.Issues.Count - leftOut)}."
            + (leftOut > 0 ? $" Left out on purpose: {Number(leftOut)}." : "")
            + (incomplete[FileTree.Root] ? $" {Incomplete}." : ""));
        foreach (var (index, path) in Entries(tree, cancel))
        {
            var flags = tree.Flags(index) & ~EntryFlags.Folder;
            Row(
                path, TypeOf(tree, index), tree.HasUnknownSize(index) ? "" : Number(tree.Size(index)), OnDisk(index), Date(tree.Modified(index)),
                flags == EntryFlags.None ? "" : flags.ToString(),
                tree.IsFolder(index) && incomplete[index] ? Incomplete : "");
        }

        foreach (var issue in scan.Issues)
            Row(issue.Path, issue.Reason == IssueReason.LeftOut ? "Left out" : "Unreadable", "", "", "", issue.Reason.ToString(), issue.Detail);

        string OnDisk(int index) => scan.HasSizeOnDisk && !tree.HasUnknownSize(index) ? Number(tree.Allocated(index)) : "";

        void Row(params ReadOnlySpan<string> fields)
        {
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0)
                    writer.Write(',');
                writer.Write(CsvField(fields[i]));
            }

            writer.Write("\r\n");
        }
    }

    public static void WriteJson(ScanResult scan, Stream output, CancellationToken cancel)
    {
        using var writer = new Utf8JsonWriter(output);
        var tree = scan.Tree;
        var incomplete = tree.FindIncomplete();
        writer.WriteStartObject();
        writer.WriteString("root", ValidText(tree.RootPath));
        writer.WriteString("mode", scan.Mode.ToString());
        writer.WriteBoolean("limited", scan.IsLimited);
        writer.WriteBoolean("cancelled", scan.Cancelled);
        writer.WriteBoolean("complete", scan.IsComplete);
        writer.WriteString("startedAt", scan.StartedAt);
        writer.WriteNumber("seconds", Math.Round(scan.Duration.TotalSeconds, 3));
        writer.WriteNumber("files", tree.FileCount(FileTree.Root));
        writer.WriteNumber("folders", tree.FolderCount(FileTree.Root));
        writer.WriteNumber("size", tree.Size(FileTree.Root));
        if (scan.HasSizeOnDisk)
            writer.WriteNumber("sizeOnDisk", tree.Allocated(FileTree.Root));
        // unlike "complete", this is only about the sizes, not about dates that couldn't be read
        writer.WriteBoolean("incomplete", incomplete[FileTree.Root]);
        if (scan.Usage is { } usage)
        {
            writer.WriteStartObject("volume");
            writer.WriteNumber("total", usage.Total);
            writer.WriteNumber("free", usage.Free);
            writer.WriteEndObject();
        }

        if (scan.Unaccounted is { } unaccounted)
            writer.WriteNumber("unaccounted", unaccounted);

        writer.WriteStartArray("issues");
        foreach (var issue in scan.Issues)
        {
            writer.WriteStartObject();
            writer.WriteString("path", ValidText(issue.Path));
            writer.WriteString("reason", issue.Reason.ToString());
            writer.WriteString("detail", ValidText(issue.Detail));
            writer.WriteEndObject();
            FlushIfFull();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("entries");
        foreach (var (index, path) in Entries(tree, cancel))
        {
            writer.WriteStartObject();
            writer.WriteString("path", ValidText(path));
            writer.WriteString("type", TypeOf(tree, index).ToLowerInvariant());
            if (!tree.HasUnknownSize(index))
            {
                writer.WriteNumber("size", tree.Size(index));
                if (scan.HasSizeOnDisk)
                    writer.WriteNumber("sizeOnDisk", tree.Allocated(index));
            }

            if (tree.IsFolder(index) && incomplete[index])
                writer.WriteBoolean("incomplete", true);
            if (tree.Modified(index) is { } modified)
                writer.WriteString("modified", Date(modified));
            var flags = tree.Flags(index) & ~EntryFlags.Folder;
            if (flags != EntryFlags.None)
                writer.WriteString("flags", flags.ToString());
            writer.WriteEndObject();
            FlushIfFull();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();

        // the writer keeps everything in memory until it is told not to
        void FlushIfFull()
        {
            if (writer.BytesPending > 1 << 16)
                writer.Flush();
        }
    }

    private static IEnumerable<(int Index, string Path)> Entries(FileTree tree, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var (parent, parentPath) = (-1, "");
        var written = 0;
        var walk = new TreeWalk(tree, EntryFilter.Everything, FileTree.Root);
        while (walk.Next(out var index))
        {
            if ((++written & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            // neighbours share their folder, so its path is only put together once
            if (tree.Parent(index) != parent)
            {
                parent = tree.Parent(index);
                parentPath = tree.FullPath(parent);
                if (parentPath[^1] != tree.Separator)
                    parentPath += tree.Separator;
            }

            yield return (index, parentPath + tree.Name(index));
        }
    }

    private static string TypeOf(FileTree tree, int index) =>
        tree.Has(index, EntryFlags.Link) ? "Link" : tree.IsFolder(index) ? "Folder" : "File";

    private static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static string Date(DateTime? date) => date?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? "";

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string CsvField(string text)
    {
        // spreadsheets run text that starts like this as a formula, and a file name can contain anything
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '＝' or '＋' or '－' or '＠')
            text = "'" + text;
        // semicolon and tab: spreadsheets split at them in some countries, and what follows could be a formula again
        return text.AsSpan().ContainsAny("\",;\t\r\n") || text.StartsWith(' ') || text.EndsWith(' ')
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;
    }

    /// <summary>Replaces broken characters, which Windows allows in names but JSON doesn't.</summary>
    private static string ValidText(string text) =>
        text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF') ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) : text;
}
