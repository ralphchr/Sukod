using System.Diagnostics;

namespace Sukod.Tests.Windows;

/// <summary>A folder of its own under the temp folder, deleted with everything in it at the end.</summary>
public sealed class TestFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("sukod-test-").FullName;

    public string this[string name] => $@"{Path}\{name}";

    /// <summary>Writes a file exactly as named, also when the name ends in a dot or space.</summary>
    public string File(string name, int size = 0, FileAttributes attributes = FileAttributes.Normal)
    {
        var path = this[name];
        Directory.CreateDirectory(@"\\?\" + path[..path.LastIndexOf('\\')]);
        System.IO.File.WriteAllBytes(@"\\?\" + path, new byte[size]);
        System.IO.File.SetAttributes(@"\\?\" + path, attributes);
        return path;
    }

    public string Folder(string name)
    {
        Directory.CreateDirectory(@"\\?\" + this[name]);
        return this[name];
    }

    public void Junction(string name, string target) => Run("cmd", "/c", "mklink", "/J", this[name], target);

    public void HardLink(string name, string target) => Run("cmd", "/c", "mklink", "/H", this[name], target);

    public static void Run(string program, params string[] arguments) => Assert.True(TryRun(program, arguments));

    public static bool TryRun(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true })!;
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    public void Dispose()
    {
        Assert.StartsWith(System.IO.Path.Join(System.IO.Path.GetTempPath(), "sukod-test-"), Path);
        Delete(new DirectoryInfo(@"\\?\" + Path));
    }

    // Directory.Delete can't remove junctions below a \\?\ path without administrator rights
    internal static void Delete(DirectoryInfo folder)
    {
        foreach (var item in folder.EnumerateFileSystemInfos())
        {
            if (item is DirectoryInfo { LinkTarget: null } inside)
            {
                Delete(inside);
                continue;
            }

            item.Attributes &= ~FileAttributes.ReadOnly;
            item.Delete();
        }

        folder.Delete();
    }
}
