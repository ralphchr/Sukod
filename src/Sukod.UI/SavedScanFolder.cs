using System.Globalization;
using Sukod.Core;

namespace Sukod.UI;

/// <summary>Saved scans in the app's private folder.</summary>
public sealed class SavedScanFolder(string folder)
{
    public IReadOnlyList<FileInfo> List()
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*" + SavedScans.Extension)
                .OrderByDescending(file => file.LastWriteTimeUtc).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public Task SaveAsync(OpenScan scan, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        return WholeFile.WriteAsync(Path.Combine(folder, FileName(scan) + SavedScans.Extension),
            output => SavedScans.SaveAsync(scan.Result, output, cancel));
    }

    public static async Task<OpenScan> LoadAsync(Stream input, string name, DateTimeOffset savedAt, CancellationToken cancel) =>
        new(await SavedScans.LoadAsync(input, cancel), name, savedAt);

    /// <summary>A name that works on every system, with the time so scans of the same place don't replace each other.</summary>
    public static string FileName(OpenScan scan)
    {
        var name = string.Concat(scan.Name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : ' ')).Trim();
        var time = scan.Result.StartedAt.LocalDateTime.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        return name.Length == 0 ? time : $"{name} {time}";
    }
}
