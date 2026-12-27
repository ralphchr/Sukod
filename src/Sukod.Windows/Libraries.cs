using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Avalonia;

// our own calls into Windows never take a library that lies next to the exe
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Sukod.Windows;

/// <summary>
/// The libraries that draw the window. The released exe has them inside, but Windows can only load them from files.
/// .NET could unpack them too, but always into a folder of the user. Any other program could change them there, and .NET
/// would even take Windows' own libraries from that folder, before the first line of this program runs.
/// </summary>
internal static class Libraries
{
    // everyone may read them, so that a program in the same folder can still be started without administrator rights
    private const string Rights = "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";

    private static readonly SecurityIdentifier[] Administrators =
    [
        new(WellKnownSidType.LocalSystemSid, null),
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        // the part of Windows that owns Program Files
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"),
    ];

    /// <summary>Must run before anything of Avalonia. Throws when the libraries can't be put in a safe place.</summary>
    public static void Load()
    {
        using var packed = typeof(Libraries).Assembly.GetManifestResourceStream("libraries.zip");
        if (packed is null)
            return; // not the released exe, and .NET finds them by itself

        var isPrivileged = Environment.IsPrivilegedProcess;
        var root = Environment.GetFolderPath(
            isPrivileged ? Environment.SpecialFolder.ProgramFiles : Environment.SpecialFolder.LocalApplicationData);
        var loaded = new Dictionary<string, nint>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Unpack(packed, root, typeof(Libraries).Assembly.GetName().Version!.ToString(3), isPrivileged))
        {
            using (file)
                loaded.Add(Path.GetFileNameWithoutExtension(file.Name), NativeLibrary.Load(file.Name));
        }

        // without this, .NET would first look for each of them next to the exe
        foreach (var type in (Type[])[typeof(SkiaSharp.SKObject), typeof(HarfBuzzSharp.Blob), typeof(Win32PlatformOptions)])
            NativeLibrary.SetDllImportResolver(type.Assembly, Find);

        nint Find(string name, Assembly assembly, DllImportSearchPath? _) =>
            loaded.TryGetValue(Path.GetFileNameWithoutExtension(name), out var library) ? library
                : NativeLibrary.Load(name, assembly, DllImportSearchPath.System32);
    }

    /// <summary>
    /// Writes the files that are missing or different, and returns all of them open, so that nobody can change them
    /// before they are loaded.
    /// </summary>
    /// <param name="isPrivileged">Only accepts folders and files that nobody but administrators can change.</param>
    internal static List<FileStream> Unpack(Stream packed, string root, string version, bool isPrivileged)
    {
        var folder = new DirectoryInfo(root);
        foreach (var name in (string[])["", "Sukod", version])
        {
            folder = new DirectoryInfo(Path.Join(folder.FullName, name));
            if (!isPrivileged)
            {
                folder.Create();
                continue;
            }

            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(Rights);
            // does nothing when the folder is already there
            folder.Create(security);
            if (!IsProtected(folder))
                throw new IOException(
                    $"With administrator rights it needs a folder that other programs can't change, and {folder.FullName} isn't one. "
                    + "Rename or delete that folder and start Sukod again.");
        }

        var files = new List<FileStream>();
        try
        {
            using var libraries = new ZipArchive(packed);
            foreach (var library in libraries.Entries)
            {
                var path = Path.Join(folder.FullName, library.Name);
                files.Add(OpenSame(library, path, isPrivileged) ?? Replace(library, path, isPrivileged));
            }

            return files;
        }
        catch
        {
            files.ForEach(file => file.Dispose());
            throw;
        }
    }

    private static FileStream Replace(ZipArchiveEntry library, string path, bool isPrivileged)
    {
        var unfinished = $"{path}.{Guid.NewGuid():N}";
        try
        {
            library.ExtractToFile(unfinished);
            File.Move(unfinished, path, true);
        }
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && File.Exists(path))
        {
            // another start can have done the same just now, and then it is already in use
        }
        finally
        {
            File.Delete(unfinished);
        }

        return OpenSame(library, path, isPrivileged) ?? throw new IOException($"{path} was changed and can't be replaced.");
    }

    /// <summary>The file when it has the right content, open in a way that keeps others from changing it.</summary>
    private static FileStream? OpenSame(ZipArchiveEntry library, string path, bool isPrivileged)
    {
        if (!File.Exists(path) || (isPrivileged && !IsProtected(new FileInfo(path))))
            return null;
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var content = library.Open();
        byte[] expected = new byte[1 << 16], found = new byte[1 << 16];
        while (true)
        {
            var count = content.ReadAtLeast(expected, expected.Length, false);
            var same = expected.AsSpan(0, count).SequenceEqual(found.AsSpan(0, file.ReadAtLeast(found, found.Length, false)));
            if (same && count > 0)
                continue;
            if (same)
                return file;
            file.Dispose();
            return null;
        }
    }

    /// <summary>True when it is no link, and nobody but administrators and Windows owns it or can change it.</summary>
    internal static bool IsProtected(FileSystemInfo item)
    {
        FileSystemSecurity security = item is DirectoryInfo folder ? folder.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        return (item.Attributes & FileAttributes.ReparsePoint) == 0
            && Administrators.Contains(security.GetOwner(typeof(SecurityIdentifier)))
            && security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().All(
                rule => rule.AccessControlType == AccessControlType.Deny
                    // says nothing about this folder, only about new ones in it
                    || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0
                    || Administrators.Contains(rule.IdentityReference)
                    || (rule.FileSystemRights & ~(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) == 0);
    }
}
