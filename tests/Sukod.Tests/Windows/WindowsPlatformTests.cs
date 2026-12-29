using System.ComponentModel;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests.Windows;

/// <summary>Runs on its own, because the backup privilege applies to the whole process.</summary>
[CollectionDefinition(nameof(WindowsPlatformTests), DisableParallelization = true)]
[Collection(nameof(WindowsPlatformTests))]
public sealed class WindowsPlatformTests : IDisposable
{
    private readonly WindowsPlatform _platform = new(null);

    public void Dispose() => WindowsPlatform.SetBackupPrivilege(false);

    [Fact]
    public void Full_access_needs_approval_until_the_app_runs_as_administrator()
    {
        var modes = _platform.GetAccessModes();

        Assert.Equal([AccessMode.Standard, AccessMode.Full], modes.Select(mode => mode.Mode));
        Assert.Equal(("Limited", AccessState.Granted), (modes[0].Name, modes[0].State));
        Assert.Equal(Environment.IsPrivilegedProcess ? AccessState.Granted : AccessState.NeedsApproval, modes[1].State);
        if (!Environment.IsPrivilegedProcess)
        {
            Assert.False(WindowsPlatform.SetBackupPrivilege(true));
            Assert.Throws<InvalidOperationException>(() => _platform.CreateLister(AccessMode.Full));
        }
    }

    /// <summary>Scans on GitHub are the only proof of this mode, so there it must never be left out.</summary>
    [Fact]
    public async Task Full_access_reads_folders_that_deny_it_and_changes_nothing()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var folder = new TestFolder();
        var file = folder.File(@"closed\deeper\inside", 5000, FileAttributes.Hidden);
        byte[] bytes = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))];
        using (var stream = File.OpenWrite(file)) // File.WriteAllBytes refuses hidden files
            stream.Write(bytes);
        var closed = new DirectoryInfo(folder[@"closed"]);
        FileSystemInfo[] items = [new FileInfo(file), new DirectoryInfo(folder[@"closed\deeper"]), closed];
        var before = Details();
        var rule = new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Deny);
        foreach (var item in items)
            Change(item, security => security.AddAccessRule(rule));
        try
        {
            var closedOff = Permissions();

            // the same process without the privilege, or the test would prove nothing
            WindowsPlatform.SetBackupPrivilege(false);
            var limited = await Scan(AccessMode.Standard);
            Assert.Equal((closed.FullName, IssueReason.AccessDenied), limited.Issues.Select(issue => (issue.Path, issue.Reason)).Single());
            Assert.Equal((false, 0L), (limited.IsComplete, limited.Tree.Size(FileTree.Root)));
            Assert.Throws<UnauthorizedAccessException>(() => _platform.CreateLister(AccessMode.Standard).OpenRead(file).Dispose());

            Assert.SkipUnless(
                Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
                "Needs administrator rights.");
            var full = await Scan(AccessMode.Full);
            Assert.Empty(full.Issues);
            Assert.Equal((true, 5000L), (full.IsComplete, full.Tree.Size(FileTree.Root)));
            Assert.Equal(file, full.Tree.FullPath(full.Tree.Count - 1));
            using (var content = _platform.CreateLister(AccessMode.Full).OpenRead(file))
            {
                var read = new byte[bytes.Length];
                content.ReadExactly(read);
                Assert.Equal(bytes, read);
                Assert.Equal(-1, content.ReadByte());
            }

            Assert.Equal(closedOff, Permissions());
        }
        finally
        {
            foreach (var item in items.Reverse())
                Change(item, security => security.RemoveAccessRule(rule));
        }

        Assert.Equal(before, Details());
        Assert.Equal(bytes, File.ReadAllBytes(file));

        Task<ScanResult> Scan(AccessMode mode) =>
            Scanner.ScanAsync(new ScanRequest(folder.Path, mode, _platform.CreateLister(mode)), null, cancel);

        string[] Permissions() =>
        [
            .. items.Select(item => SecurityOf(item).GetSecurityDescriptorSddlForm(
                AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access)),
        ];

        // everything below the test folder, so that nothing new goes unnoticed; reading a file may change its access date
        string[] Details() =>
        [
            .. new DirectoryInfo(folder.Path).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Select(item =>
                {
                    // a listing can show the date a folder had before something was put into it
                    item.Refresh();
                    return $"{item.FullName} {item.Attributes} {item.CreationTimeUtc:O} {item.LastWriteTimeUtc:O} {(item as FileInfo)?.Length}";
                })
                .Order(StringComparer.Ordinal),
        ];

        static FileSystemSecurity SecurityOf(FileSystemInfo item) =>
            item is DirectoryInfo inner ? inner.GetAccessControl() : ((FileInfo)item).GetAccessControl();

        static void Change(FileSystemInfo item, Action<FileSystemSecurity> change)
        {
            var security = SecurityOf(item);
            change(security);
            if (item is DirectoryInfo inner)
                inner.SetAccessControl((DirectorySecurity)security);
            else
                ((FileInfo)item).SetAccessControl((FileSecurity)security);
        }
    }

    [Theory]
    [InlineData(@"X:\")]
    [InlineData(@"X:\with space\and ""quote")]
    [InlineData(null)]
    public void The_restarted_app_gets_the_scan_path(string? path)
    {
        var info = WindowsPlatform.RestartInfo(path);

        Assert.Equal(("runas", true), (info.Verb, info.UseShellExecute));
        Assert.Equal(path, WindowsPlatform.FromArguments([.. info.ArgumentList]).StartupScanPath);
    }

    [Theory]
    [InlineData(1223)] // the user clicked No
    [InlineData(1260)] // blocked by a policy
    public async Task A_refused_restart_is_declined(int error)
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Never asks when it already has the rights.");
        var platform = new WindowsPlatform(null) { Start = _ => throw new Win32Exception(error) };

        Assert.Equal(AccessRequestResult.Declined, await platform.RequestAccessAsync(AccessMode.Full, null));
    }

    [Fact]
    public void The_system_drive_is_a_location_with_its_usage()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;

        var location = Assert.Single(_platform.GetLocations(AccessMode.Standard), location => location.Path == root);

        Assert.Equal(LocationKind.Drive, location.Kind);
        Assert.EndsWith($"({root[..2]})", location.Name);
        Assert.Equal(new DriveInfo(root).TotalSize, location.Usage!.Total);
        Assert.InRange(location.Usage.Free, 1, location.Usage.Total - 1);
        Assert.NotNull(_platform.GetUsage(root[..2]));
        Assert.Null(_platform.GetUsage(Environment.SystemDirectory));
    }

    [Fact]
    public void Protected_paths_are_on_the_real_system_drive()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        var paths = _platform.ProtectedPaths;

        Assert.Contains(Path.GetDirectoryName(Environment.SystemDirectory)!, paths.Folders);
        Assert.Contains(root + "System Volume Information", paths.Folders);
        Assert.Contains(root + "Recovery", paths.Folders);
        Assert.Contains(root + "pagefile.sys", paths.Files);
        Assert.Contains(root + "bootmgr", paths.Files);
        Assert.Contains(paths.Folders, folder => folder.EndsWith(@"\WindowsApps", StringComparison.Ordinal));
        Assert.Equal(
            [root + "Program Files", root + "Program Files (x86)", root + "ProgramData", root + @"Users\*\AppData"], paths.ProgramFolders);
    }

    [Fact]
    public void Folders_of_all_cloud_services_and_accounts_are_found()
    {
        var name = @"Software\sukod-test-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var accounts = Registry.CurrentUser.CreateSubKey(name + @"\First!account\UserSyncRoots"))
            {
                accounts.SetValue("one", @"X:\one\Cloud");
                accounts.SetValue("two", @"X:\two\Cloud\");
                accounts.SetValue("empty", "");
                accounts.SetValue("odd", 5);
            }

            using (var accounts = Registry.CurrentUser.CreateSubKey(name + @"\Second!account\UserSyncRoots"))
                accounts.SetValue("one", @"X:\");
            Registry.CurrentUser.CreateSubKey(name + @"\Unfinished").Dispose();
            using var closed = Registry.CurrentUser.CreateSubKey(name + @"\Closed!account\UserSyncRoots");
            closed.SetValue("one", @"X:\closed");
            var rule = new RegistryAccessRule(
                WindowsIdentity.GetCurrent().User!, RegistryRights.QueryValues, AccessControlType.Deny);
            var security = closed.GetAccessControl();
            security.AddAccessRule(rule);
            closed.SetAccessControl(security);
            try
            {
                Assert.Throws<SecurityException>(
                    () => Registry.CurrentUser.OpenSubKey(name + @"\Closed!account\UserSyncRoots"));
                Assert.Equal(
                    [@"X:\", @"X:\one\Cloud", @"X:\two\Cloud"],
                    WindowsPlatform.FindSyncedFolders(Registry.CurrentUser, name).Order(StringComparer.Ordinal));
            }
            finally
            {
                security.RemoveAccessRule(rule);
                closed.SetAccessControl(security);
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(name, false);
        }

        Assert.Empty(WindowsPlatform.FindSyncedFolders(Registry.CurrentUser, name));
    }
}
