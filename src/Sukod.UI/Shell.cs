using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Sukod.Core;
using Sukod.UI.Pages;

namespace Sukod.UI;

public sealed record Tab(string Name, string Icon, Page Page);

/// <summary>State of the whole app: which page is open, the current scan, and questions and messages on top.</summary>
public sealed class Shell : Observable
{
    /// <summary>How long closing waits for a step that may never end, for example on a drive that hangs.</summary>
    public static readonly TimeSpan CloseAnyway = TimeSpan.FromSeconds(5);

    private readonly Stack<Page> _history = new();
    private readonly SemaphoreSlim _asking = new(1);
    private ScanningPage? _scanning;
    private Page _page;
    private OpenScan? _scan;
    private SearchPage? _search;
    private Dialog? _dialog;
    private Notice? _notice;
    private Work? _work;
    private Notice? _waitNotice;
    // what failed, while the reason for waiting is shown instead
    private Notice? _covered;
    private long? _lastAnswer;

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
            if (value is not null && value != ActiveTab)
                Show(value.Page == Start ? Home : value.Page);
        }
    }

    /// <summary>The tab that is marked. None is while a page is open that belongs to all of them.</summary>
    public Tab? ActiveTab => _page is SearchPage or SettingsPage ? null : CurrentTab;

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

    /// <summary>The one thing that is going on besides a scan.</summary>
    public Work? Work
    {
        get => _work;
        private set
        {
            if (Set(ref _work, value))
                Changed(nameof(IsFree));
        }
    }

    public bool IsFree => Work is null;

    /// <summary>
    /// Access of the scan on screen and whether it is complete. Without one, the access that is on: the chosen one only counts
    /// once it is allowed.
    /// </summary>
    public string AccessText
    {
        get
        {
            if (ShownScan is null && _scanning is null && !Start.CanScan)
                return "No file access";
            var name = HasShortAccess ? ShownMode.ToString() : ModeName(ShownMode);
            return IsCancelled ? $"{name}, cancelled"
                : IsLimited && !HasShortAccess && !name.Equals("Limited", StringComparison.OrdinalIgnoreCase) ? $"{name}, limited"
                : name;
        }
    }

    /// <summary>What a screen reader says, where the colour doesn't tell that something is missing.</summary>
    public string AccessLabel => !HasShortAccess || (ShownScan is null && _scanning is null && !Start.CanScan) ? AccessText
        : Texts.Mode(ShownMode) + (IsCancelled ? ", cancelled" : IsLimited ? ", limited" : "");

    /// <summary>
    /// Android has three modes, and their full names would take half the header of a phone. There the short name opens the
    /// explanation, because a finger can't point at something to read more.
    /// </summary>
    public bool HasShortAccess => Start.Modes.Any(item => item.Info.Mode == AccessMode.Shizuku);

    public string AccessExplanation => AccessHint ?? Start.Modes.FirstOrDefault(item => item.Info.Mode == ShownMode)?.Info.Explanation ?? AccessLabel;

    public string? AccessHint => IsCancelled ? "This scan was cancelled before it reached everything."
        : IsLimited ? "Some folders are always out of reach without more access."
        : null;

    public bool IsIncomplete => IsLimited || IsCancelled;

    public bool IsLimited => ShownScan is { Result.IsLimited: true };

    public bool IsCancelled => ShownScan is { Result.Cancelled: true };

    /// <summary>Raised when another copy of the app takes over.</summary>
    public event Action? CloseRequested;

    /// <summary>The scan the current page is about.</summary>
    private OpenScan? ShownScan => CurrentTab == Tabs[0] && _page is not SearchPage ? null : _scan;

    private AccessMode ShownMode => ShownScan?.Result.Mode ?? _scanning?.Mode ?? Start.GrantedLike(Start.Mode);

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

    /// <summary>The search in the scan on screen.</summary>
    public SearchPage? Search => _search;

    /// <summary>Does nothing without a scan. What was searched before is still there.</summary>
    public void OpenSearch()
    {
        if (_search is null || _page == _search)
            return;
        _search.WantsText = !_search.IsActive;
        Open(_search);
    }

    /// <summary>The app is in front again, maybe after the user changed something in the settings of the phone.</summary>
    public Task ResumedAsync()
    {
        (_page as AppsPage)?.Resumed();
        return Start.ResumedAsync();
    }

    /// <summary>Closes the topmost thing. False when there is nothing left to close.</summary>
    public bool Back()
    {
        if (Dialog is { } dialog)
            dialog.No();
        else if (_page is ScanningPage scanning)
            scanning.Cancel();
        else if (_page.Back())
            return true;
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
        // a question must never change under the pointer, so the next one waits
        await _asking.WaitAsync();
        // nobody waits for the answer any more, and the open question would keep the window from closing
        if (Work is { IsStopping: true })
        {
            _asking.Release();
            return false;
        }

        // the second click of a double click must not answer a question that nobody has read
        if (_lastAnswer is { } time && Stopwatch.GetElapsedTime(time) < Dialog.LockTime)
            dialog.Lock();
        Dialog = dialog;
        // counts from when it is really on screen
        Dispatcher.UIThread.Post(() => _ = dialog.UnlockAsync(), DispatcherPriority.Background);
        var answer = await dialog.Answer;
        Dialog = null;
        _lastAnswer = Stopwatch.GetTimestamp();
        _asking.Release();
        return answer;
    }

    /// <summary>
    /// Runs one thing at a time, because they all use the same files and totals. When it has to wait, the reason is shown
    /// and nothing happens. An error of any kind ends up on screen, because nothing else would notice it.
    /// </summary>
    public async Task RunAsync(Work work, Func<Task> run, string failed)
    {
        if (ShowWork())
            return;
        if (Start.IsAsking || (_scanning is not null && !work.FitsWithScan))
        {
            ShowWait("This has to wait until the scan has ended.");
            return;
        }

        ClearNotice();
        Work = work;
        try
        {
            await run();
        }
        catch (OperationCanceledException) when (work.IsStopping)
        {
        }
        catch (Exception e)
        {
            Notice = new Notice($"{failed} {e.Message}");
        }
        finally
        {
            Work = null;
            EndWait();
            work.End();
        }
    }

    /// <summary>Shows a window of the system. Some phones have no app for it, and nobody else would notice the error.</summary>
    public async Task<T?> PickAsync<T>(Func<Task<T>> pick)
    {
        try
        {
            return await pick();
        }
        catch (Exception)
        {
            Notice = new Notice("The system's window for choosing files didn't open. This device may have no app for it.");
            return default;
        }
    }

    /// <summary>Stops what is going on and waits for its last step, so that closing the app never cuts anything off.</summary>
    public async Task StopAsync()
    {
        if (Work is not { } work)
            return;
        work.StopWith($"Stopping, then Sukod closes. After {CloseAnyway.Seconds} seconds you can close it again to end at once, but that may cut off the item in progress.");
        Dialog?.No();
        await work.Ended;
    }

    /// <summary>Shows what is going on instead of starting a scan next to it. False when nothing is.</summary>
    public bool ShowRunning()
    {
        if (ShowWork())
            return true;
        if (_scanning is null)
            return false;
        Show(_scanning);
        return true;
    }

    public async Task ScanAsync(string path, string name, AccessMode mode)
    {
        if (ShowRunning())
            return;
        ClearNotice();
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
        EndWait();
        Use(new OpenScan(result, name));
    }

    /// <summary>Shows the results of a scan in new pages.</summary>
    public void Use(OpenScan scan)
    {
        _scan = scan;
        _search = new SearchPage(this, scan);
        while (Tabs.Count > 1)
            Tabs.RemoveAt(Tabs.Count - 1);
        var overview = new OverviewPage(this, scan);
        Tabs.Add(new Tab("Overview", "IconOverview", overview));
        Tabs.Add(new Tab("Folders", "IconFolders", new FoldersPage(this, scan)));
        Tabs.Add(new Tab("Breakdown", "IconBreakdown", new BreakdownPage(this, scan)));
        Tabs.Add(new Tab("Duplicates", "IconCopies", new DuplicatesPage(this, scan)));
        Show(overview);
        Changed(nameof(Scan));
    }

    public void DismissNotice() => Notice = Notice == _waitNotice ? _covered : null;

    /// <summary>Call after something that <see cref="AccessText"/> depends on changed.</summary>
    public void AccessChanged()
    {
        Changed(nameof(AccessText));
        Changed(nameof(AccessHint));
        Changed(nameof(AccessLabel));
        Changed(nameof(HasShortAccess));
        Changed(nameof(AccessExplanation));
        Changed(nameof(IsIncomplete));
    }

    private bool ShowWork()
    {
        if (Work is null)
            return false;
        ShowWait($"{Work.Text}. {Work.Reason}");
        return true;
    }

    private void ShowWait(string reason)
    {
        if (Notice != _waitNotice)
            _covered = Notice is { HasAction: true } ? Notice : null;
        Notice = _waitNotice = new Notice(reason);
    }

    private void EndWait()
    {
        if (Notice is not null && Notice == _waitNotice)
            Notice = _covered;
    }

    /// <summary>For something new. Only a message that leads to what failed stays, because nothing else says it.</summary>
    private void ClearNotice()
    {
        EndWait();
        if (Notice is not { HasAction: true, IsDone: false })
            Notice = null;
    }

    private void SetPage(Page page)
    {
        if (Notice is { IsDone: true } && page != _page)
            Notice = null;
        _page = page;
        page.Shown();
        Changed(nameof(Page));
        Changed(nameof(CurrentTab));
        Changed(nameof(ActiveTab));
        AccessChanged();
    }
}
