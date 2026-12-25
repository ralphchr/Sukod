using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using Sukod.Core;
using Sukod.UI.Pages;

namespace Sukod.UI;

public sealed record Tab(string Name, string Icon, Page Page);

/// <summary>State of the whole app: which page is open, the current scan, and questions and messages on top.</summary>
public sealed class Shell : Observable
{
    private readonly Stack<Page> _history = new();
    private ScanningPage? _scanning;
    private Page _page;
    private OpenScan? _scan;
    private Dialog? _dialog;
    private Notice? _notice;

    public Shell(IPlatform platform)
    {
        Platform = platform;
        Settings = new Settings(platform.DataFolder);
        SavedScans = new SavedScanFolder(Path.Combine(platform.DataFolder, "scans"));
        Start = new StartPage(this);
        _page = Start;
        Tabs = [new Tab("Scan", "IconDrive", Start)];
    }

    public IPlatform Platform { get; }

    public Settings Settings { get; }

    public SavedScanFolder SavedScans { get; }

    public StartPage Start { get; }

    public ObservableCollection<Tab> Tabs { get; }

    /// <summary>File pickers of the window, set while the interface is on screen.</summary>
    public IStorageProvider? Storage { get; set; }

    public Page Page => _page;

    /// <summary>The tab of the current page, or the one it was opened from.</summary>
    public Tab? CurrentTab
    {
        get => Tabs.FirstOrDefault(tab => tab.Page == (_history.LastOrDefault() ?? _page)) ?? Tabs[0];
        set
        {
            if (value is not null && value != CurrentTab)
                Show(value.Page == Start ? Home : value.Page);
        }
    }

    public OpenScan? Scan => _scan;

    public Dialog? Dialog
    {
        get => _dialog;
        private set => Set(ref _dialog, value);
    }

    public Notice? Notice
    {
        get => _notice;
        set => Set(ref _notice, value);
    }

    /// <summary>Access of the scan on screen and whether it is complete, or the access chosen for the next scan.</summary>
    public string AccessText
    {
        get
        {
            if (ShownScan is null && _scanning is null && !Start.CanScan)
                return "No file access";
            var name = ModeName(ShownScan?.Result.Mode ?? _scanning?.Mode ?? Start.Mode);
            return IsCancelled ? $"{name}, cancelled"
                : IsLimited && !name.Equals("Limited", StringComparison.OrdinalIgnoreCase) ? $"{name}, limited"
                : name;
        }
    }

    public string? AccessHint => IsCancelled ? "This scan was cancelled before it reached everything."
        : IsLimited ? "Some folders are always out of reach without more access."
        : null;

    public bool IsIncomplete => IsLimited || IsCancelled;

    public bool IsLimited => ShownScan is { Result.IsLimited: true };

    public bool IsCancelled => ShownScan is { Result.Cancelled: true };

    /// <summary>Raised when another copy of the app takes over.</summary>
    public event Action? CloseRequested;

    /// <summary>The scan the current page is about.</summary>
    private OpenScan? ShownScan => CurrentTab == Tabs[0] ? null : _scan;

    /// <summary>The first tab shows the running scan while there is one.</summary>
    private Page Home => _scanning ?? (Page)Start;

    public void Close() => CloseRequested?.Invoke();

    public string ModeName(AccessMode mode) =>
        Start.Modes.FirstOrDefault(item => item.Info.Mode == mode)?.Info.Name ?? Texts.Mode(mode);

    /// <summary>Opens a page from a tab. There is nothing to go back to.</summary>
    public void Show(Page page)
    {
        _history.Clear();
        SetPage(page);
    }

    /// <summary>Opens a page on top of the current one.</summary>
    public void Open(Page page)
    {
        _history.Push(_page);
        SetPage(page);
    }

    public void OpenSettings()
    {
        if (_page is not SettingsPage)
            Open(new SettingsPage(this));
    }

    /// <summary>Closes the topmost thing. False when there is nothing left to close.</summary>
    public bool Back()
    {
        if (Dialog is { } dialog)
            dialog.No();
        else if (_page is ScanningPage scanning)
            scanning.Cancel();
        else if (_history.TryPop(out var previous))
            SetPage(previous);
        else if (_page != Home)
            Show(Home);
        else
            return false;
        return true;
    }

    public async Task<bool> AskAsync(Dialog dialog)
    {
        Dialog?.No();
        Dialog = dialog;
        var answer = await dialog.Answer;
        if (Dialog == dialog)
            Dialog = null;
        return answer;
    }

    /// <summary>Shows the running scan instead of starting a second one. False when there is none.</summary>
    public bool ShowRunningScan()
    {
        if (_scanning is null)
            return false;
        Show(_scanning);
        return true;
    }

    public async Task ScanAsync(string path, string name, AccessMode mode)
    {
        if (ShowRunningScan())
            return;
        Notice = null;
        var page = _scanning = new ScanningPage(this, path, name, mode);
        Show(page);
        ScanResult result;
        try
        {
            result = await page.RunAsync();
        }
        catch (Exception e)
        {
            // any error at all: a page whose scan has ended would never close again
            _scanning = null;
            Show(Start);
            Notice = new Notice($"{name} couldn't be scanned. {e.Message}");
            return;
        }

        _scanning = null;
        Use(new OpenScan(result, name));
    }

    /// <summary>Shows the results of a scan in new pages.</summary>
    public void Use(OpenScan scan)
    {
        _scan = scan;
        while (Tabs.Count > 1)
            Tabs.RemoveAt(Tabs.Count - 1);
        var overview = new OverviewPage(this, scan);
        Tabs.Add(new Tab("Overview", "IconOverview", overview));
        Tabs.Add(new Tab("Folders", "IconFolders", new FoldersPage(this, scan)));
        Show(overview);
        Changed(nameof(Scan));
    }

    public void DismissNotice() => Notice = null;

    /// <summary>Call after something that <see cref="AccessText"/> depends on changed.</summary>
    public void AccessChanged()
    {
        Changed(nameof(AccessText));
        Changed(nameof(AccessHint));
        Changed(nameof(IsIncomplete));
    }

    private void SetPage(Page page)
    {
        _page = page;
        page.Shown();
        Changed(nameof(Page));
        Changed(nameof(CurrentTab));
        AccessChanged();
    }
}
