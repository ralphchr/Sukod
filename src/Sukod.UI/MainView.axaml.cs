using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sukod.UI.Controls;

namespace Sukod.UI;

public partial class MainView : UserControl
{
    /// <summary>Below this width the floating bar and page titles need two rows.</summary>
    public const double Narrow = 720;

    /// <summary>Below this width not even the tabs at the bottom have room for a name and an icon in one.</summary>
    private const double Tiny = 360;

    /// <summary>Below this width a table leaves out some columns, so that names keep their room.</summary>
    private const double Medium = 1000;

    /// <summary>Below this height, on a phone held sideways, the header has to be small.</summary>
    private const double Low = 500;

    private readonly Shell _shell;
    private IInputElement? _focusBefore;
    private bool _started;
    private TopLevel? _top;
    private long? _closeAsked;

    public MainView() : this(new Shell(App.Platform))
    {
    }

    public MainView(Shell shell)
    {
        _shell = shell;
        DataContext = shell;
        InitializeComponent();
        Pages.SelectionChanged += (_, _) =>
        {
            // a new list marks its first tab for a moment, which must not close the page that is open
            if (Pages is { IsLoaded: true, SelectedItem: Tab tab })
                _shell.CurrentTab = tab;
        };
        // reachable with Tab only when there is something to scroll
        Details.ScrollChanged += (_, _) => Details.Focusable = Details.Extent.Height > Details.Viewport.Height;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            Classes.Set("narrow", Bounds.Width < Narrow);
            Classes.Set("tiny", Bounds.Width < Tiny);
            Classes.Set("medium", Bounds.Width < Medium);
            Classes.Set("low", Bounds.Height < Low);
            Classes.Set("tight", Bounds.Width < Narrow || Bounds.Height < Low);
            Bar.IsLow = Bounds.Height < Low;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GlassSpeed.Measured += UpdateEffects;
        _shell.Settings.PropertyChanged += SettingsChanged;
        _shell.PropertyChanged += ShellChanged;
        _shell.CloseRequested += CloseWindow;
        if (Application.Current?.TryGetFeature<IActivatableLifetime>() is { } lifetime)
            lifetime.Activated += Activated;
        var top = _top = TopLevel.GetTopLevel(this)!;
        top.BackRequested += BackRequested;
        // on the window, because without a focused control no key ever reaches this view
        top.KeyDown += KeyPressed;
        if (top is Window window)
            window.Closing += WindowClosing;
        _shell.Storage = top.StorageProvider;
        UpdateEffects();
        if (_started)
            return;
        _started = true;
        _ = _shell.Start.ContinueAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        GlassSpeed.Measured -= UpdateEffects;
        _shell.Settings.PropertyChanged -= SettingsChanged;
        _shell.PropertyChanged -= ShellChanged;
        _shell.CloseRequested -= CloseWindow;
        if (Application.Current?.TryGetFeature<IActivatableLifetime>() is { } lifetime)
            lifetime.Activated -= Activated;
        _top!.BackRequested -= BackRequested;
        _top.KeyDown -= KeyPressed;
        if (_top is Window window)
            window.Closing -= WindowClosing;
        base.OnDetachedFromVisualTree(e);
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
            e.Handled = Back();
        else if (e is { Key: Key.F, KeyModifiers: KeyModifiers.Control } && _shell is { Dialog: null, Search: { } search })
        {
            _shell.OpenSearch();
            search.WantsText = true;
        }
    }

    private void BackRequested(object? sender, RoutedEventArgs e) => e.Handled = Back();

    /// <summary>Marking rows by touch ends first.</summary>
    private bool Back()
    {
        if (_shell.Dialog is not null
            || this.GetVisualDescendants().OfType<RowList>().FirstOrDefault(list => list is { IsMarking: true, IsEffectivelyVisible: true }) is not { } list)
            return _shell.Back();
        list.Selection.Clear();
        return true;
    }

    private void Activated(object? sender, ActivatedEventArgs e) => _ = _shell.ResumedAsync();

    private async void WindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _closeAsked ??= Stopwatch.GetTimestamp();
        if (_shell.IsFree || Stopwatch.GetElapsedTime(_closeAsked.Value) >= Shell.CloseAnyway)
            return;
        e.Cancel = true;
        await _shell.StopAsync();
        CloseWindow();
    }

    private void CloseWindow() => (TopLevel.GetTopLevel(this) as Window)?.Close();

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e) => UpdateEffects();

    private void ShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Shell.Dialog))
            MoveFocus();
        else if (e.PropertyName == nameof(Shell.Page))
            KeepFocus();
    }

    private void UpdateEffects()
    {
        var reduced = _shell.Settings.ReduceEffects;
        Glass.SetLevel(this, reduced ? GlassLevel.Solid : GlassSpeed.BestLevel);
        Classes.Set("motion", !reduced);
    }

    /// <summary>Keeps the keyboard inside an open question and puts it back afterwards.</summary>
    private void MoveFocus()
    {
        var open = _shell.Dialog is not null;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        if (open && _focusBefore is null)
            _focusBefore = focus?.GetFocusedElement();
        Below.IsEnabled = !open;
        if (open)
        {
            // the question's buttons exist only after its content was laid out
            Dispatcher.UIThread.Post(() => No.Focus(), DispatcherPriority.Loaded);
            return;
        }

        (_focusBefore as Control)?.Focus();
        _focusBefore = null;
        KeepFocus();
    }

    /// <summary>The focused control left with its page, so Tab goes on from the start of the new one.</summary>
    private void KeepFocus() => Dispatcher.UIThread.Post(() =>
    {
        if (_shell.Dialog is null && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
            Body.Focus();
    }, DispatcherPriority.Loaded);
}
