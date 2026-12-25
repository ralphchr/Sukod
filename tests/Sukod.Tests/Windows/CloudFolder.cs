using System.Runtime.InteropServices;

namespace Sukod.Tests.Windows;

/// <summary>Turns a test folder into a cloud folder, as OneDrive does, but with no app behind it that could download.</summary>
public sealed class CloudFolder : IDisposable
{
    private readonly string _path;

    public CloudFolder(string path)
    {
        _path = path;
        var registration = new Registration
        {
            Size = Marshal.SizeOf<Registration>(), Name = "Sukod test", Version = "1", Provider = Guid.NewGuid(),
        };
        var policies = new Policies { Size = Marshal.SizeOf<Policies>(), Hydration = 2, Population = 2 };
        var result = CfRegisterSyncRoot(path, registration, policies, 2); // 2: the root itself is complete
        Assert.SkipWhen(result < 0 && Environment.GetEnvironmentVariable("CI") is not null, "No cloud files on this Windows.");
        Marshal.ThrowExceptionForHR(result);
    }

    /// <summary>Adds a file or folder whose content is only online.</summary>
    public void Placeholder(string name, long size, FileAttributes attributes = FileAttributes.Normal)
    {
        var id = Marshal.StringToHGlobalUni(name);
        var info = new PlaceholderInfo
        {
            Name = Marshal.StringToHGlobalUni(name),
            Created = 132_000_000_000_000_000, Accessed = 132_000_000_000_000_000,
            Written = 132_000_000_000_000_000, Changed = 132_000_000_000_000_000,
            Attributes = attributes, FileSize = size, Id = id, IdSize = name.Length * 2,
        };
        try
        {
            Marshal.ThrowExceptionForHR(CfCreatePlaceholders(_path, ref info, 1, 0, out _));
        }
        finally
        {
            Marshal.FreeHGlobal(info.Name);
            Marshal.FreeHGlobal(id);
        }
    }

    public void Dispose() => Marshal.ThrowExceptionForHR(CfUnregisterSyncRoot(_path));

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private class Registration
    {
        public int Size;
        public string? Name;
        public string? Version;
        public nint Identity;
        public int IdentitySize;
        public nint FileIdentity;
        public int FileIdentitySize;
        public Guid Provider;
    }

    [StructLayout(LayoutKind.Sequential)]
    private class Policies
    {
        public int Size;
        public ushort Hydration;
        public ushort HydrationModifier;
        public ushort Population;
        public ushort PopulationModifier;
        public int InSync;
        public int HardLinks;
        public int Management;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PlaceholderInfo
    {
        public nint Name;
        public long Created;
        public long Accessed;
        public long Written;
        public long Changed;
        public FileAttributes Attributes;
        public long FileSize;
        public nint Id;
        public int IdSize;
        public int Flags;
        public int Result;
        public long Usn;
    }

    [DllImport("cldapi", CharSet = CharSet.Unicode)]
    private static extern int CfRegisterSyncRoot(string path, Registration registration, Policies policies, int flags);

    [DllImport("cldapi", CharSet = CharSet.Unicode)]
    private static extern int CfUnregisterSyncRoot(string path);

    [DllImport("cldapi", CharSet = CharSet.Unicode)]
    private static extern int CfCreatePlaceholders(string path, ref PlaceholderInfo infos, int count, int flags, out int done);
}
