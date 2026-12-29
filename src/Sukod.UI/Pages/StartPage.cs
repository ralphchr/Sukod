using Avalonia.Platform.Storage;
using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>Choose a place, an access mode or a saved scan.</summary>
public sealed class StartPage(Shell shell) : Page(shell)
{
    private IReadOnlyList<ModeItem> _modes = [];
    private ModeItem? _selectedMode;
    private IReadOnlyList<LocationItem> _locations = [];
    private IReadOnlyList<SavedScanItem> _saved = [];
    private (string Path, string Name)? _waiting;
    private Notice? _refreshNotice;
    private bool _choseMode;

    public override string Title => "Choose what to scan";

    public IReadOnlyList<ModeItem> Modes => _modes;

    /// <summary>The first location is shown larger.</summary>
    public IReadOnlyList<LocationItem> Locations => _locations;

    public IReadOnlyList<SavedScanItem> Saved => _saved;

    public bool HasSaved => _saved.Count > 0;

    public AccessMode Mode => _selectedMode?.Info.Mode ?? AccessMode.Standard;

    /// <summary>
    /// Without any access Android still lists folders but leaves out every file without an error, so a scan would look
    /// complete and empty. No scan is offered until access is there.
    /// </summary>
    public bool CanScan => _modes.Any(mode => mode.Info is { Mode: AccessMode.Standard, State: AccessState.Granted });

    /// <summary>A request for access is open. The app may restart after it.</summary>
    public bool IsAsking { get; private set; }

    /// <summary>The access that has to be allowed first.</summary>
    public AccessModeInfo? Missing => _modes.FirstOrDefault(mode => mode.Info is { Mode: AccessMode.Standard, State: AccessState.NeedsApproval })?.Info;

    public override void Shown() => _ = RefreshAsync();

    /// <summary>Reads modes, locations and saved scans again. When that fails, the page keeps what it has and a message says so.</summary>
    public async Task<bool> RefreshAsync()
    {
        try
        {
            (var modes, _saved) = await Task.Run(() =>
                (Shell.Platform.GetAccessModes(), Shell.SavedScans.List().Select(file => new SavedScanItem(this, file)).ToList()));
            UseModes(modes);
            var mode = Mode;
            var locations = await Task.Run(() => Shell.Platform.GetLocations(mode));
            _locations = locations.Select((place, i) => i == 0 ? new MainLocationItem(this, place) : new LocationItem(this, place)).ToList();
            if (Shell.Notice == _refreshNotice)
                Shell.Notice = null;
            return true;
        }
        catch (Exception)
        {
            // from here only the button starts a promised scan, because later it would come over whatever is open then
            var place = _waiting;
            _waiting = null;
            // a second failure in a row must not take the promised scan from the button
            if (place is null && _refreshNotice is not null && Shell.Notice == _refreshNotice)
                return false;
            // goes with this page, which also tries again whenever it opens
            Shell.Notice = _refreshNotice = new Notice("The access and the places to scan couldn't be read.", "Try again", () =>
            {
                _waiting = place;
                _ = ResumedAsync();
            }) { IsDone = true };
            return false;
        }
        finally
        {
            Changed("");
            Shell.AccessChanged();
        }
    }

    /// <summary>The app is in front again, maybe after a visit to the system settings.</summary>
    public async Task ResumedAsync()
    {
        if (!await RefreshAsync() || _waiting is not { } place)
            return;
        _waiting = null;
        if (_selectedMode is { Info.State: AccessState.Granted })
            await Shell.ScanAsync(place.Path, place.Name, Mode);
        else
            Shell.Notice = new Notice("Access is still off, so nothing was scanned.");
    }

    /// <summary>Continues the scan the app restarted for.</summary>
    public async Task ContinueAsync()
    {
        _ = Task.Run(Shell.SavedScans.RemoveLeftovers);
        // Android can close the app's window during the visit to the system settings and make a new one after it
        await Shell.ResumedAsync();
        if (Shell.Platform.StartupScanPath is not { } path || BestGranted() is not { } mode)
            return;
        Select(mode);
        var name = _locations.FirstOrDefault(item => item.Place.Path == path)?.Name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        await Shell.ScanAsync(path, name.Length == 0 ? path : name, mode.Info.Mode);
    }

    public void Choose(ModeItem mode)
    {
        _choseMode = true;
        Select(mode);
    }

    /// <summary>Asks for the access without which nothing can be scanned.</summary>
    public async Task Allow()
    {
        if (Missing is not { } missing)
            return;
        var answer = await RequestAsync(missing.Mode, null);
        await RefreshAsync();
        if (answer == AccessRequestResult.Restarting)
            Shell.Close();
        else if (answer == AccessRequestResult.Declined)
            Shell.Notice = new Notice("Access is still off. Sukod can't scan without it.");
    }

    /// <summary>Asks for the chosen access if needed. When it is declined, the scan still runs with what is allowed.</summary>
    public async Task ScanAsync(string path, string name)
    {
        if (Shell.ShowRunning() || IsAsking || !CanScan || _selectedMode is not { } chosen)
            return;
        // this one takes the place of a scan that still waits
        _waiting = null;
        if (chosen.Info.State == AccessState.NeedsApproval)
        {
            switch (await RequestAsync(chosen.Info.Mode, path))
            {
                case null:
                    return;
                case AccessRequestResult.Restarting:
                    Shell.Close();
                    return;
                case AccessRequestResult.SettingsOpened:
                    _waiting = (path, name);
                    Shell.Notice = new Notice("Turn on access for Sukod, then come back. The scan starts by itself.");
                    return;
                case AccessRequestResult.Declined:
                    chosen = BestGranted()!;
                    break;
            }
        }

        await Shell.ScanAsync(path, name, chosen.Info.Mode);
    }

    public async Task PickFolder()
    {
        if (Shell.Storage is not { CanPickFolder: true } storage)
            return;
        var folders = await Shell.PickAsync(() => storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder to scan" }));
        if (folders is not [var folder, ..])
            return;
        if (PickedFolder.PathOf(folder, _locations.Select(item => item.Place)) is { } path)
            await ScanAsync(path, folder.Name.Length == 0 ? path : folder.Name);
        else
            Shell.Notice = new Notice("This folder can't be scanned from here. Choose it under the device's own storage.");
    }

    public async Task PickSavedScan()
    {
        if (Shell.Storage is not { CanOpen: true } storage)
            return;
        var files = await Shell.PickAsync(() => storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open a saved scan" }));
        if (files is not [var file, ..])
            return;
        await OpenAsync(file.OpenReadAsync, Path.GetFileNameWithoutExtension(file.Name), null);
    }

    /// <summary>Loads a saved scan and shows it.</summary>
    public Task OpenAsync(Func<Task<Stream>> open, string name, DateTimeOffset? savedAt)
    {
        var work = new Work($"Opening {name}");
        return Shell.RunAsync(work, async () =>
        {
            await using var input = await open();
            Shell.Use(await SavedScanFolder.LoadAsync(input, savedAt ?? DateTimeOffset.Now, work.Token));
        }, $"{name} couldn't be opened.");
    }

    /// <summary>Compares a saved scan with the one that is open, whichever is older.</summary>
    public Task CompareAsync(Func<Task<Stream>> open, string name)
    {
        if (Shell.Scan is not { } current)
            return Task.CompletedTask;
        var work = new Work($"Comparing with {name}") { FitsWithScan = true };
        return Shell.RunAsync(work, async () =>
        {
            await using var input = await open();
            var other = await SavedScanFolder.LoadAsync(input, DateTimeOffset.Now, work.Token);
            if (!IsSamePlace(current.Tree, other.Tree))
            {
                Shell.Notice = new Notice($"{name} is a scan of {other.Tree.RootPath}. Only scans of the same place can be compared, and {current.Tree.RootPath} is open.");
                return;
            }

            var (older, newer) = other.Result.StartedAt <= current.Result.StartedAt ? (other, current) : (current, other);
            var page = await Task.Run(() => new ComparePage(Shell, older, newer, ScanComparison.Compare(older.Tree, newer.Tree, work.Token)));
            Shell.Open(page);
        }, $"{name} couldn't be compared.");
    }

    /// <summary>The same access when it is allowed, otherwise the normal one.</summary>
    public AccessMode GrantedLike(AccessMode mode) =>
        _modes.Any(item => item.Info.Mode == mode && item.Info.State == AccessState.Granted) ? mode : AccessMode.Standard;

    /// <summary>One request at a time. Null when it couldn't be made, and the reason is on screen.</summary>
    private async Task<AccessRequestResult?> RequestAsync(AccessMode mode, string? path)
    {
        if (IsAsking)
            return null;
        IsAsking = true;
        try
        {
            return await Shell.Platform.RequestAccessAsync(mode, path);
        }
        catch (Exception e)
        {
            Shell.Notice = new Notice($"Sukod couldn't ask for access. {e.Message}");
            return null;
        }
        finally
        {
            IsAsking = false;
        }
    }

    private static bool IsSamePlace(FileTree one, FileTree other) =>
        one.Separator == other.Separator && string.Equals(
            one.RootPath.TrimEnd(one.Separator), other.RootPath.TrimEnd(one.Separator),
            one.Separator == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private ModeItem? BestGranted() => _modes.LastOrDefault(mode => mode.Info.State == AccessState.Granted);

    private void UseModes(IReadOnlyList<AccessModeInfo> modes)
    {
        var before = _choseMode ? _selectedMode?.Info.Mode : null;
        _modes = modes.Select(info => new ModeItem(this, info)).ToList();
        // administrator rights are offered by default: Windows asks, and saying no still gives a scan
        Select(_modes.FirstOrDefault(mode => mode.Info.Mode == before && mode.IsAvailable)
               ?? _modes.LastOrDefault(mode => mode.Info.State == AccessState.Granted
                   || mode.Info is { Mode: AccessMode.Full, State: AccessState.NeedsApproval })
               ?? _modes.FirstOrDefault(mode => mode.IsAvailable));
    }

    private void Select(ModeItem? selected)
    {
        _selectedMode = selected;
        foreach (var mode in _modes)
            mode.Mark(mode == selected);
        Shell.AccessChanged();
    }
}

public sealed class ModeItem(StartPage page, AccessModeInfo info) : Observable
{
    private bool _isSelected;

    public AccessModeInfo Info { get; } = info;

    public bool IsAvailable => Info.State != AccessState.Unavailable;

    public string StateText => Info.State switch
    {
        AccessState.Granted => "Ready",
        AccessState.NeedsApproval => "Asks first",
        _ => "Not available",
    };

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !_isSelected)
                page.Choose(this);
        }
    }

    internal void Mark(bool selected) => Set(ref _isSelected, selected, nameof(IsSelected));
}

public class LocationItem(StartPage page, ScanLocation place)
{
    public ScanLocation Place { get; } = place;

    public string Name => Place.Name;

    public string Path => Place.Path;

    public string Icon => Place.Kind switch
    {
        LocationKind.InternalStorage or LocationKind.Device => "IconPhone",
        LocationKind.SdCard => "IconCard",
        _ => "IconDrive",
    };

    public bool HasUsage => Place.Usage is not null;

    public bool CanScan => page.CanScan;

    public long Used => Place.Usage?.Used ?? 0;

    public double Share => Place.Usage is { } usage ? Texts.Share(usage.Used, usage.Total) : 0;

    public string OfTotal => Place.Usage is { } usage ? $"used of {ByteSize.Format(usage.Total)}" : "";

    public string FreeText => Place.Usage is { } usage ? $"{ByteSize.Format(usage.Free)} free" : "Size unknown";

    public string ShareText => $"{Texts.Percent(Share)} full";

    public string Details => HasUsage ? $"{FreeText}, {ShareText}" : FreeText;

    public string ScanLabel => $"Scan {Name}";

    public Task Scan() => page.ScanAsync(Place.Path, Place.Name);
}

/// <summary>The first location, shown on a colour field.</summary>
public sealed class MainLocationItem(StartPage page, ScanLocation place) : LocationItem(page, place);

public sealed class SavedScanItem
{
    private readonly StartPage _page;
    private readonly FileInfo _file;
    private readonly string _date;

    /// <summary>Reads the beginning of the file.</summary>
    public SavedScanItem(StartPage page, FileInfo file)
    {
        (_page, _file) = (page, file);
        DateTimeOffset at;
        try
        {
            // the list is read again all the time, and that must not keep anyone from removing a file
            using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            (Name, at) = SavedScans.LoadTitle(input);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // still listed, so that it can be removed, and opening it tells what is wrong
            (Name, at) = (Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTime);
        }

        _date = Texts.Date(at);
        Details = $"{_date}, {ByteSize.Format(file.Length)}";
    }

    /// <summary>The scanned place.</summary>
    public string Name { get; }

    public string Details { get; }

    // several scans of one place only differ in the date
    public string OpenLabel => $"Open {Name}, {_date}";

    public string RemoveLabel => $"Remove {Name}, {_date}";

    public string CompareLabel => $"Compare {Name}, {_date}, with the open scan";

    /// <summary>There has to be something to compare with.</summary>
    public bool CanCompare => _page.Shell.Scan is not null;

    public Task Compare() => _page.CompareAsync(() => Task.Run<Stream>(_file.OpenRead), Name);

    public Task Open() => _page.OpenAsync(() => Task.Run<Stream>(_file.OpenRead), Name, _file.LastWriteTime);

    public async Task Remove()
    {
        var sure = await _page.Shell.AskAsync(new Dialog(
            "Remove this saved scan?", $"{Name} from {_date} is deleted for good. The files it lists are not touched.", "Remove"));
        if (!sure)
            return;
        try
        {
            _file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _page.Shell.Notice = new Notice($"{Name} couldn't be removed. {e.Message}");
        }

        await _page.RefreshAsync();
    }
}
