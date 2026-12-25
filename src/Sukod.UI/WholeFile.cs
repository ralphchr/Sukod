using System.Text.RegularExpressions;
using Avalonia.Platform.Storage;

namespace Sukod.UI;

/// <summary>Writes files that are either complete or not there.</summary>
public static partial class WholeFile
{
    /// <summary>Writes under a new name first, so after an error or a cancel an existing file is still as it was.</summary>
    public static async Task WriteAsync(string path, Func<Stream, Task> write)
    {
        var partial = $"{path}.{Path.GetRandomFileName()}.part";
        // outside the try, because only a file made here may be deleted
        var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write);
        try
        {
            await using (output)
                await write(output);
            File.Move(partial, path, true);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
    }

    /// <summary>True for a name that <see cref="WriteAsync(string, Func{Stream, Task})"/> uses until the file is complete.</summary>
    public static bool IsPartial(string name, string extension) =>
        PartialEnd().Match(name) is { Success: true } end && name.AsSpan(0, end.Index).EndsWith(extension);

    /// <summary>Writes a file chosen by the user.</summary>
    public static async Task WriteAsync(IStorageFile file, Func<Stream, Task> write)
    {
        if (file.TryGetLocalPath() is { } path)
        {
            await WriteAsync(path, write);
            return;
        }

        // Android gives no path to put a second file next to. Opening empties the file, so from then on its content
        // comes from here. Before that it could be an older file, which must stay.
        var output = await file.OpenWriteAsync();
        try
        {
            await using (output)
                await write(output);
        }
        catch
        {
            await file.DeleteAsync();
            throw;
        }
    }

    // as in Path.GetRandomFileName
    [GeneratedRegex(@"\.[a-z0-9]{8}\.[a-z0-9]{3}\.part\z")]
    private static partial Regex PartialEnd();
}
