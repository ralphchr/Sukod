using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class MountTableTests
{
    /// <summary>Shortened from a real Android 16, with a card and a partition below /mnt as on many phones.</summary>
    private static readonly MountTable Phone = new("""
        /sys/block/loop1/loop/backing_file:/data/some image.img
        /sys/block/loop6/loop/backing_file:/system/apex/com.android.art.apex
        /sys/block/loop9/loop/backing_file:/data/apex/decompressed/com.android.bt.apex
        /sys/block/dm-53/slaves/loop9
        35 34 254:5 / / ro,relatime shared:1 - ext4 /dev/block/dm-5 ro
        36 35 0:18 / /dev rw shared:2 - tmpfs tmpfs rw
        38 35 0:20 / /proc rw shared:4 - proc proc rw
        39 35 0:21 / /sys rw shared:5 - sysfs sysfs rw
        41 35 0:22 / /mnt rw shared:7 - tmpfs tmpfs rw
        43 41 0:22 /user /mnt/androidwritable rw shared:15 master:7 - tmpfs tmpfs rw
        44 35 253:49 / /metadata rw shared:8 - ext4 /dev/block/vdd1 rw
        45 35 254:4 / /vendor ro shared:9 - ext4 /dev/block/dm-4 ro
        46 41 259:9 / /mnt/vendor/persist rw - ext4 /dev/block/sda9 rw
        49 35 0:23 / /apex rw - tmpfs tmpfs rw
        50 49 7:48 / /apex/com.android.art@1 ro - ext4 /dev/block/loop6 ro
        51 49 254:53 / /apex/com.android.bt ro - ext4 /dev/block/dm-53 ro
        52 35 7:8 / /image ro - ext4 /dev/block/loop1 ro
        115 35 0:22 /user/0 /storage rw shared:7 - tmpfs tmpfs rw
        117 35 254:55 / /data rw shared:36 - ext4 /dev/block/dm-55 rw
        119 35 0:37 / /data_mirror rw shared:37 - tmpfs tmpfs rw
        121 119 254:55 /user /data_mirror/data_ce/null rw shared:36 - ext4 /dev/block/dm-55 rw
        234 117 254:55 /data /data/user/0 rw shared:36 - ext4 /dev/block/dm-55 rw
        97 115 0:78 / /storage/emulated rw shared:27 - fuse /dev/fuse rw
        98 41 0:78 / /mnt/user/0/emulated rw shared:27 - fuse /dev/fuse rw
        99 41 254:55 /media /mnt/pass_through/0/emulated rw shared:36 - ext4 /dev/block/dm-55 rw
        100 41 179:1 / /mnt/media_rw/1234-ABCD rw - vfat /dev/block/vold/public:179,1 rw
        101 41 179:1 / /mnt/pass_through/0/1234-ABCD rw - vfat /dev/block/vold/public:179,1 rw
        102 115 0:80 / /storage/1234-ABCD rw - fuse /dev/fuse rw
        103 117 0:90 / /data/with\040space rw - tmpfs tmpfs rw

        """.ReplaceLineEndings("\n"));

    [Fact]
    public void Every_partition_is_scanned_once() => Assert.Equal(
        ["/", "/data", "/metadata", "/mnt/media_rw/1234-ABCD", "/mnt/vendor/persist", "/vendor"], Phone.Scanned.Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("/", "proc", "made up by the system (proc)")]
    [InlineData("/", "sys", "made up by the system (sysfs)")]
    [InlineData("/", "dev", "in memory")]
    [InlineData("/", "apex", "in memory")]
    [InlineData("/apex", "com.android.art@1", "counted in /system/apex/com.android.art.apex")]
    [InlineData("/apex", "com.android.bt", "counted in /data/apex/decompressed/com.android.bt.apex")]
    [InlineData("/", "image", "counted in /data/some image.img")]
    [InlineData("/", "storage", "in memory")]
    [InlineData("/", "data_mirror", "in memory")]
    [InlineData("/data/user", "0", "counted in /data/data")]
    [InlineData("/storage", "emulated", "counted in /data/media")]
    [InlineData("/storage", "1234-ABCD", "counted in /mnt/media_rw/1234-ABCD")]
    [InlineData("/mnt/pass_through/0", "emulated", "counted in /data/media")]
    [InlineData("/mnt/pass_through/0", "1234-ABCD", "counted in /mnt/media_rw/1234-ABCD")]
    [InlineData("/data", "with space", "in memory")]
    // a partition is mounted below /mnt, so the scan goes through there, but only to that partition
    [InlineData("/mnt", "pass_through", "in memory")]
    [InlineData("/mnt", "androidwritable", "in memory")]
    [InlineData("/mnt", "a file", "in memory")]
    [InlineData("/mnt/vendor", "other", "in memory")]
    public void What_is_no_storage_or_counted_elsewhere_is_left_out(string folder, string name, string reason) =>
        Assert.Contains(reason, Phone.WhySkipped(folder, name));

    [Theory]
    [InlineData("/", "data")]
    [InlineData("/", "vendor")]
    [InlineData("/", "system")]
    [InlineData("/", "mnt")]
    [InlineData("/mnt", "vendor")]
    [InlineData("/mnt", "media_rw")]
    [InlineData("/mnt/media_rw", "1234-ABCD")]
    [InlineData("/mnt/vendor", "persist")]
    [InlineData("/mnt/vendor/persist", "file")]
    [InlineData("/data", "media")]
    [InlineData("/data", "data")]
    [InlineData("/data", "user")]
    [InlineData("/data/user", "10")]
    // a scan can also start in a place that a scan of the whole device leaves out
    [InlineData("/data/user/0", "app")]
    [InlineData("/mnt/pass_through/0/emulated", "0")]
    public void Everything_else_is_scanned(string folder, string name) => Assert.Null(Phone.WhySkipped(folder, name));

    [Theory]
    [InlineData("/data/user", true)]
    [InlineData("/data/media/0", false)]
    [InlineData("/dat", false)]
    public void Only_folders_around_mounts_need_a_closer_look(string folder, bool expected) =>
        Assert.Equal(expected, Phone.HasMountsIn(folder));

    [Theory]
    // unknown file systems, an overlay that hides the files below it, and a network folder of another app
    [InlineData("9 1 0:9 / /x rw - newfs none rw")]
    [InlineData("9 1 0:9 / /x rw - overlay overlay rw,lowerdir=/x")]
    [InlineData("9 1 0:9 / /x rw - fuse remote: rw")]
    [InlineData("9 1 0:9 / /x/emulated rw - fuse.sshfs /dev/fuse rw")]
    // a card that isn't mounted itself, old Android with an unknown source, and files that are gone or on no known storage
    [InlineData("9 1 0:9 / /x/1234-ABCD rw - fuse /dev/fuse rw")]
    [InlineData("9 1 0:9 / /x rw - sdcardfs none rw")]
    [InlineData("9 1 7:0 / /x ro - ext4 /dev/block/loop0 ro")]
    [InlineData("/sys/block/loop0/loop/backing_file:/data/a (deleted)\n9 1 7:0 / /x ro - ext4 /dev/block/loop0 ro")]
    [InlineData("/sys/block/loop0/loop/backing_file:/tmp/a\n8 1 0:8 / /tmp rw - tmpfs none rw\n9 1 7:0 / /x ro - ext4 /dev/block/loop0 ro")]
    [InlineData("/sys/block/loop0/loop/backing_file:/x/a\n9 1 7:0 / /x ro - ext4 /dev/block/loop0 ro")]
    // the other place is hidden by a mount on top of it
    [InlineData("8 1 0:8 / /system/bin rw - tmpfs none rw\n9 1 8:1 /system/bin/x /x ro - ext4 a ro")]
    public void What_is_not_known_to_be_counted_elsewhere_is_scanned(string mounts) =>
        Assert.Contains(new MountTable("1 0 8:1 / / rw - ext4 a rw\n" + mounts).Scanned, path => path.StartsWith("/x"));

    [Fact]
    public void A_place_under_a_later_mount_on_its_parent_folder_does_not_count()
    {
        // partition 2 is mounted at /a/x and at /longer, and then something else is mounted at /a
        var table = new MountTable("""
            1 0 8:1 / / rw - ext4 a rw
            2 1 8:2 / /a/x rw - ext4 b rw
            3 1 8:2 / /longer rw - ext4 b rw
            4 1 8:3 / /a rw - ext4 c rw
            """);

        Assert.Equal(["/", "/a", "/longer"], table.Scanned.Order(StringComparer.Ordinal));
        Assert.Null(table.WhySkipped("/", "longer"));
    }

    [Fact]
    public void Of_mounts_on_top_of_each_other_only_the_last_one_counts()
    {
        var table = new MountTable("""
            1 0 8:1 / / rw - ext4 a rw
            2 1 8:2 / /a rw - ext4 b rw
            3 2 8:3 / /a rw - ext4 c rw
            4 2 8:4 / /a/below rw - ext4 d rw
            5 3 8:5 / /a/above rw - ext4 e rw
            """);
        Assert.Equal(["/", "/a", "/a/above"], table.Scanned.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_app_that_is_still_downloading_is_counted_where_its_blocks_are()
    {
        var table = new MountTable("""
            1 0 8:1 / / rw - ext4 a rw
            2 1 8:2 / /data rw - f2fs b rw
            3 2 0:9 / /data/incremental/MT_1/mount rw - incremental-fs /data/incremental/MT_1/backing_store rw
            4 2 0:9 /st_1 /data/app/some.app rw - incremental-fs /data/incremental/MT_1/backing_store rw
            """);
        Assert.Equal(["/", "/data"], table.Scanned.Order(StringComparer.Ordinal));
        Assert.Equal("This is counted in /data/incremental/MT_1/backing_store.", table.WhySkipped("/data/app", "some.app"));
    }

    [Fact]
    public void Older_phones_name_the_real_place_of_shared_storage() => Assert.Equal(
        ["/"], new MountTable("1 0 8:1 / / rw - ext4 a rw\n2 1 0:9 / /mnt/runtime/default/emulated rw - sdcardfs /data/media rw").Scanned);

    [Fact]
    public void Two_folders_of_one_partition_are_both_scanned_unless_one_contains_the_other()
    {
        var table = new MountTable("""
            1 0 8:1 / / rw - ext4 a rw
            2 1 8:2 /a /one rw - ext4 b rw
            3 1 8:2 /b /two rw - ext4 b rw
            4 1 8:2 /a/inside /three rw - ext4 b rw
            5 1 8:2 /a /again rw - ext4 b rw
            """);
        Assert.Equal(["/", "/one", "/two"], table.Scanned.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_table_that_cannot_be_read_stops_the_scan() =>
        Assert.Throws<IOException>(() => new MountTable("cat: /proc/self/mountinfo: Permission denied"));
}
