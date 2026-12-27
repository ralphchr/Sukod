using System.Text.RegularExpressions;

namespace Sukod.Droid.Shell;

/// <summary>
/// Decides what a scan of the whole device leaves out: what only exists in memory, and what is counted elsewhere in the
/// same scan. Android shows the same files in many places: /data/media/0 is also /storage/emulated/0, and /data/data is
/// also /data/user/0. Everything that isn't known to be one of these is scanned.
/// </summary>
internal sealed partial class MountTable
{
    /// <summary>What is mounted at a path now, without the mounts that others hide.</summary>
    private readonly Dictionary<string, Mount> _mounts = [];

    /// <summary>What a block device shows: "dm-36" is on "loop47", and "loop47" is the file "/data/apex/some.apex".</summary>
    private readonly Dictionary<string, string> _below = [];

    /// <summary>For every mount point, why it is left out or null, and if its content is counted.</summary>
    private readonly Dictionary<string, (string? Reason, bool IsCounted)> _decisions = [];

    /// <param name="table">
    /// The content of /proc/self/mountinfo, in root mode after "/sys/block/loop0/loop/backing_file:path" for loop
    /// devices and "/sys/block/dm-0/slaves/loop0" for devices on top of them.
    /// </param>
    public MountTable(string table)
    {
        var all = new List<Mount>();
        foreach (var line in table.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Below().Match(line) is { Success: true } below)
            {
                _below[below.Groups[1].Value] = below.Groups[2].Value;
                continue;
            }

            var fields = line.Split(' ');
            var type = Array.IndexOf(fields, "-") + 1;
            if (type < 6 || type + 1 >= fields.Length)
                throw new IOException("The list of mounts can't be read.");
            all.Add(new Mount(
                fields[0], fields[1], Unescape(fields[4]), fields[2], Unescape(fields[3]), fields[type], Unescape(fields[type + 1])));
        }

        // from the outside in: a mount can only be seen when the one that it was put on is the one around it
        var lowest = all.Find(mount => mount.Path == "/" && !all.Exists(other => other != mount && other.Id == mount.Parent))
            ?? throw new IOException("The list of mounts can't be read.");
        foreach (var level in all.GroupBy(mount => mount.Path).OrderBy(level => level.Key.Length))
        {
            var top = MountOf(level.Key);
            var others = level.ToList();
            while (others.FindLast(mount => top is null ? mount == lowest : mount.Parent == top.Id) is { } next)
            {
                others.Remove(next);
                _mounts[level.Key] = top = next;
            }
        }

        foreach (var mount in _mounts.Values)
            Decide(mount);
    }

    /// <summary>The file systems that a scan of the whole device covers, each once.</summary>
    public IEnumerable<string> Scanned => from mount in _decisions where mount.Value.Reason is null select mount.Key;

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
        return _mounts.ContainsKey(path) ? _decisions[path].Reason
            : LeadsToStorage(folder) && MountOf(folder) is { } around ? _decisions[around.Path].Reason
            : null;
    }

    private bool LeadsToStorage(string path) => Scanned.Any(mount => mount == path || IsInside(mount, path));

    private (string? Reason, bool IsCounted) Decide(Mount mount)
    {
        if (_decisions.TryGetValue(mount.Path, out var known))
            return known;
        // a mount that leads back to itself while it is being decided proves nothing
        _decisions[mount.Path] = ("", false);
        return _decisions[mount.Path] = mount switch
        {
            { Path: "/" } => (null, true),
            { Type: "tmpfs" or "ramfs" or "devtmpfs" } => ("This is kept in memory and not on the storage.", false),
            { Type: "proc" or "sysfs" or "configfs" or "debugfs" or "tracefs" or "securityfs" or "selinuxfs" or "cgroup"
                or "cgroup2" or "pstore" or "bpf" or "devpts" or "fusectl" or "functionfs" or "binder" or "binfmt_misc"
                or "mqueue" or "hugetlbfs" or "efivarfs" } =>
                ($"This is made up by the system ({mount.Type}) and takes no storage.", false),
            _ => Original(mount) is { } original ? ($"This is counted in {original}.", true) : (null, true),
        };
    }

    /// <summary>Another place in the same scan that has the content of this mount, or null.</summary>
    private string? Original(Mount mount)
    {
        var name = mount.Path[(mount.Path.LastIndexOf('/') + 1)..];
        var source = mount.Type switch
        {
            // Android's own view of shared storage and of memory cards
            "fuse" when mount.Source == "/dev/fuse" && name == "emulated" => "/data/media",
            "fuse" when mount.Source == "/dev/fuse" && _mounts.ContainsKey("/mnt/media_rw/" + name) => "/mnt/media_rw/" + name,
            "sdcardfs" or "esdfs" => mount.Source,
            // apps that can be used while they are still downloading, with their blocks in this folder
            "incremental-fs" => mount.Source,
            _ => FileOf(mount.Source),
        };
        if (source is ['/', ..] && MountOf(source) is { } holder && Decide(holder).IsCounted)
            return source;

        foreach (var other in _mounts.Values)
        {
            if (other.Device != mount.Device
                || !(other.Root == mount.Root ? IsBefore(other.Path, mount.Path) : IsInside(mount.Root, other.Root)))
                continue;
            var same = $"{other.Path.TrimEnd('/')}/{mount.Root[other.Root.Length..].TrimStart('/')}";
            same = same.Length > 1 ? same.TrimEnd('/') : same;
            // something else can be mounted over the other place
            if (MountOf(same) == other && Decide(other).IsCounted)
                return same;
        }

        return null;
    }

    /// <summary>The file that a loop device shows, also when another device lies on top of it.</summary>
    private string? FileOf(string source)
    {
        var below = source.StartsWith("/dev/", StringComparison.Ordinal) ? source[(source.LastIndexOf('/') + 1)..] : null;
        for (var steps = 0; below is not null && steps < 5; steps++)
        {
            if (below.StartsWith('/'))
                return below.EndsWith(" (deleted)", StringComparison.Ordinal) ? null : below;
            below = _below.GetValueOrDefault(below);
        }

        return null;
    }

    private Mount? MountOf(string path)
    {
        for (; path.Length > 1; path = path[..path.LastIndexOf('/')])
        {
            if (_mounts.TryGetValue(path, out var mount))
                return mount;
        }

        return _mounts.GetValueOrDefault("/");
    }

    private static bool IsBefore(string path, string other) => (path.Length, path).CompareTo((other.Length, other)) < 0;

    private static bool IsInside(string path, string folder) =>
        path.Length > folder.Length && path.StartsWith(folder, StringComparison.Ordinal)
        && (folder[^1] == '/' || path[folder.Length] == '/');

    private static string Unescape(string field) =>
        Escaped().Replace(field, match => ((char)Convert.ToInt32(match.Value[1..], 8)).ToString());

    [GeneratedRegex(@"\\[0-7]{3}")]
    private static partial Regex Escaped();

    [GeneratedRegex("^/sys/block/([^/]+)/(?:loop/backing_file:|slaves/)(.+)")]
    private static partial Regex Below();

    private sealed record Mount(string Id, string Parent, string Path, string Device, string Root, string Type, string Source);
}
