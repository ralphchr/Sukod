using Android.App;
using Android.App.Usage;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.OS.Storage;
using Android.Provider;
using Sukod.Core;
using Sukod.Droid.Shell;
using Environment = Android.OS.Environment;

namespace Sukod.Droid;

public sealed class AndroidPlatform(Context context) : IPlatform
{
    private const string WholeDevice = "/";

    private readonly ShizukuAccess _shizuku = new(context);
    private readonly RootAccess _root = new(context);

    public string? StartupScanPath => null;

    public IFileRemover Remover { get; } = new AndroidRemover();

    public string DataFolder => context.FilesDir!.Path;

    public ProtectedPaths ProtectedPaths
    {
        get
        {
            var folders = GetLocations(AccessMode.Standard).Select(location => location.Path + "/Android").ToArray();
            return new([.. folders.SelectMany(folder => (string[])[folder + "/data", folder + "/obb"])], [])
            {
                // what an app keeps in Android/media goes when it is uninstalled
                ProgramFolders = folders,
            };
        }
    }

    public AccessState? AppUsageState =>
        ((AppOpsManager)context.GetSystemService(Context.AppOpsService)!)
            .CheckOpNoThrow(AppOpsManager.OpstrGetUsageStats!, Process.MyUid(), context.PackageName!) == AppOpsManagerMode.Allowed
            ? AccessState.Granted
            : AccessState.NeedsApproval;

    public IReadOnlyList<AccessModeInfo> GetAccessModes() =>
    [
        Environment.IsExternalStorageManager
            ? new(AccessMode.Standard, "All files access", AccessState.Granted,
                "Finds everything in shared storage and on SD cards. Android keeps the private files of other apps closed.")
            : new(AccessMode.Standard, "All files access", AccessState.NeedsApproval,
                "Without this permission Android hides most files, so Sukod can't scan. Turn it on in the system settings."),
        new(AccessMode.Shizuku, "Shizuku", _shizuku.State, _shizuku.Explanation, Experimental: true),
        new(AccessMode.Root, "Root", _root.State, _root.Explanation, Experimental: true),
    ];

    public Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath) => mode switch
    {
        AccessMode.Shizuku => _shizuku.RequestAsync(),
        AccessMode.Root => _root.RequestAsync(),
        AccessMode.Standard => Task.FromResult(
            Environment.IsExternalStorageManager
                ? AccessRequestResult.Granted
                : OpenSettings(Settings.ActionManageAppAllFilesAccessPermission, Settings.ActionManageAllFilesAccessPermission)),
        _ => Task.FromResult(AccessRequestResult.Declined),
    };

    public Task<AccessRequestResult> RequestAppUsageAsync() => Task.FromResult(
        AppUsageState == AccessState.Granted
            ? AccessRequestResult.Granted
            : OpenSettings(Settings.ActionUsageAccessSettings, Settings.ActionUsageAccessSettings));

    public IReadOnlyList<ScanLocation> GetLocations(AccessMode mode)
    {
        var storage = (StorageManager)context.GetSystemService(Context.StorageService)!;
        return
        [
            .. mode == AccessMode.Root && _root.State == AccessState.Granted
                ? (ScanLocation[])[new(WholeDevice, "Whole device", LocationKind.Device, GetUsage(WholeDevice))]
                : [],
            .. from volume in storage.StorageVolumes
               let path = volume.Directory?.Path
               where path is not null && volume.State is Environment.MediaMounted or Environment.MediaMountedReadOnly
               select volume.IsPrimary
                   ? new ScanLocation(path, "Internal storage", LocationKind.InternalStorage, GetUsage(path))
                   : new ScanLocation(path, volume.GetDescription(context) ?? "SD card", LocationKind.SdCard, GetUsage(path)),
        ];
    }

    public DriveUsage? GetUsage(string path)
    {
        if (path == WholeDevice)
            return _root.GetUsage();
        var storage = (StorageManager)context.GetSystemService(Context.StorageService)!;
        if (!storage.StorageVolumes.Any(volume => volume.Directory?.Path == path.TrimEnd('/')))
            return null;
        try
        {
            var usage = new StatFs(path);
            return new DriveUsage(usage.TotalBytes, usage.FreeBytes);
        }
        catch (Java.Lang.IllegalArgumentException)
        {
            return null; // the card was taken out
        }
    }

    public IFileLister CreateLister(AccessMode mode)
    {
        // without this permission, Shizuku and root see more of shared storage than the app does
        var own = Environment.IsExternalStorageManager ? new AndroidLister() : null;
        return mode switch
        {
            AccessMode.Standard => new AndroidLister(),
            AccessMode.Shizuku => new ShellLister(_shizuku.Open, own),
            AccessMode.Root => new ShellLister(_root.Open, own),
            _ => throw new InvalidOperationException("Android has no such access."),
        };
    }

    public Task<AppUsageList> GetAppUsageAsync(CancellationToken cancel) => Task.Run(() =>
    {
        if (AppUsageState != AccessState.Granted)
            throw new UnauthorizedAccessException("Usage access is turned off.");
        var packages = context.PackageManager!;
        var stats = (StorageStatsManager)context.GetSystemService(Context.StorageStatsService)!;
        var apps = new List<AppUsage>();
        var missing = new List<AppIssue>();
        foreach (var app in packages.GetInstalledApplications(PackageInfoFlags.MatchAll))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var used = stats.QueryStatsForPackage(app.StorageUuid!, app.PackageName!, Process.MyUserHandle()!)!;
                // Android counts the cache as data as well, but these three are meant to be added up
                apps.Add(new AppUsage(
                    app.LoadLabel(packages), app.PackageName!, used.AppBytes, used.DataBytes - used.CacheBytes, used.CacheBytes));
            }
            catch (PackageManager.NameNotFoundException)
            {
                // removed in the meantime
            }
            catch (Exception e)
            {
                // one app must not cost the user the whole list
                missing.Add(new AppIssue(app.PackageName!, e.Message));
            }
        }

        return new AppUsageList(apps, missing);
    }, cancel);

    /// <summary>Opens this app's own page, or the list of all apps where a phone doesn't have one.</summary>
    private AccessRequestResult OpenSettings(string page, string list)
    {
        foreach (var intent in (Intent[])
                 [new(page, Android.Net.Uri.Parse("package:" + context.PackageName)), new(list)])
        {
            try
            {
                context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
                return AccessRequestResult.SettingsOpened;
            }
            catch (ActivityNotFoundException)
            {
                // try the next one
            }
        }

        return AccessRequestResult.Declined;
    }
}
