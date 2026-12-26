using Android.App;
using Android.App.Usage;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.OS.Storage;
using Android.Provider;
using Sukod.Core;
using Environment = Android.OS.Environment;

namespace Sukod.Droid;

public sealed class AndroidPlatform(Context context) : IPlatform
{
    public string? StartupScanPath => null;

    public IFileRemover Remover { get; } = new AndroidRemover();

    public string DataFolder => context.FilesDir!.Path;

    public ProtectedPaths ProtectedPaths =>
        new([.. GetLocations(AccessMode.Standard).SelectMany(
            location => (string[])[location.Path + "/Android/data", location.Path + "/Android/obb"])], []);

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
    ];

    public Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath) => Task.FromResult(
        mode != AccessMode.Standard ? AccessRequestResult.Declined
        : Environment.IsExternalStorageManager ? AccessRequestResult.Granted
        : OpenSettings(Settings.ActionManageAppAllFilesAccessPermission, Settings.ActionManageAllFilesAccessPermission));

    public Task<AccessRequestResult> RequestAppUsageAsync() => Task.FromResult(
        AppUsageState == AccessState.Granted
            ? AccessRequestResult.Granted
            : OpenSettings(Settings.ActionUsageAccessSettings, Settings.ActionUsageAccessSettings));

    public IReadOnlyList<ScanLocation> GetLocations(AccessMode mode)
    {
        var storage = (StorageManager)context.GetSystemService(Context.StorageService)!;
        return
        [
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

    public IFileLister CreateLister(AccessMode mode) =>
        mode == AccessMode.Standard ? new AndroidLister() : throw new InvalidOperationException("This access was not granted.");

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
