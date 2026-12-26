using System.Text.RegularExpressions;

namespace Sukod.Droid.Shell;

/// <summary>
/// Decides what a scan of the whole device leaves out, so that no file is counted twice and nothing that only exists in
/// memory is counted at all. Android shows the same files in many places: /data/media/0 is also /storage/emulated/0,
/// and /data/data is also /data/user/0.
/// </summary>
internal sealed partial class MountTable
{
    /// <summary>Every mount point, with the reason why it is left out or null.</summary>
    private readonly Dictionary<string, string?> _mounts = [];

    /// <param name="table">The content of /proc/self/mountinfo.</param>
    public MountTable(string table)
    {
        // a later mount hides an earlier one at the same place
        var mounts = new Dictionary<string, Mount>();
        foreach (var line in table.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ');
            var type = Array.IndexOf(fields, "-") + 1;
            if (type < 6 || type >= fields.Length)
                throw new IOException("The list of mounts can't be read.");
            var path = Unescape(fields[4]);
            mounts.Remove(path);
            mounts.Add(path, new Mount(path, fields[2], Unescape(fields[3]), fields[type]));
        }

        foreach (var (path, mount) in mounts)
        {
            _mounts[path] = WhySkipped(mount)
                ?? (mounts.Values.FirstOrDefault(other => Covers(other, mount)) is { } other
                    ? WhySkipped(other) ?? "The same files are counted in another folder."
                    : null);
        }
    }

    /// <summary>The file systems that a scan of the whole device covers, each once.</summary>
    public IEnumerable<string> Scanned => from mount in _mounts where mount.Value is null select mount.Key;

    /// <summary>False when nothing directly in this folder can be left out, which holds for almost every folder.</summary>
    public bool HasMountsIn(string folder) => _mounts.Keys.Any(path => IsInside(path, folder));

    /// <summary>
    /// Why an entry must not be entered or counted, or null. Entries are only left out inside a folder that belongs to
    /// the scan itself, so a scan can still start in one of the other places.
    /// </summary>
    public string? WhySkipped(string folder, string name)
    {
        var path = $"{folder.TrimEnd('/')}/{name}";
        if (LeadsToStorage(path))
            return null;
        return _mounts.TryGetValue(path, out var reason) ? reason : LeadsToStorage(folder) ? Around(folder) : null;
    }

    private bool LeadsToStorage(string path) =>
        _mounts.Any(mount => mount.Value is null && (mount.Key == path || IsInside(mount.Key, path)));

    /// <summary>The reason that holds for a folder because of the mount it is on.</summary>
    private string? Around(string folder)
    {
        var path = folder.TrimEnd('/');
        while (path.Length > 0)
        {
            if (_mounts.TryGetValue(path, out var reason))
                return reason;
            path = path[..path.LastIndexOf('/')];
        }

        return null;
    }

    private static string? WhySkipped(Mount mount) => mount switch
    {
        { Path: "/" } => null,
        { Path: "/apex" or "/bootstrap-apex" } =>
            "This is the content of files that are counted already.",
        { Path: var path } when IsInside(path, "/apex") || IsInside(path, "/bootstrap-apex") || mount.Device.StartsWith("7:") =>
            "This is the content of a file that is counted already.",
        { Path: var path } when IsInside(path, "/mnt/media_rw") => "An SD card or USB drive is scanned on its own.",
        { Type: "tmpfs" } => "This is kept in memory and not on the storage.",
        { Type: "fuse" or "sdcardfs" or "esdfs" or "overlay" } => "The same files are counted in another folder.",
        // only file systems on a real device have a major number
        { Device: var device } when device.StartsWith("0:") => $"This is made up by the system ({mount.Type}) and takes no storage.",
        _ => null,
    };

    private static bool Covers(Mount other, Mount mount) =>
        other.Device == mount.Device && other != mount
        && (other.Root == mount.Root
            ? (other.Path.Length, other.Path).CompareTo((mount.Path.Length, mount.Path)) < 0
            : IsInside(mount.Root, other.Root));

    private static bool IsInside(string path, string folder) =>
        path.Length > folder.Length && path.StartsWith(folder, StringComparison.Ordinal)
        && (folder[^1] == '/' || path[folder.Length] == '/');

    private static string Unescape(string field) =>
        Escaped().Replace(field, match => ((char)Convert.ToInt32(match.Value[1..], 8)).ToString());

    [GeneratedRegex(@"\\[0-7]{3}")]
    private static partial Regex Escaped();

    private sealed record Mount(string Path, string Device, string Root, string Type);
}
