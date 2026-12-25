using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Sukod.UI.Controls;

namespace Sukod.UI;

public partial class MainView : UserControl
{
    /// <summary>Below this width the floating bar and page titles need two rows.</summary>
    private const double Narrow = 720;

    private readonly Shell _shell;
    private IInputElement? _focusBefore;
    private bool _started;

    public MainView() : this(new Shell(App.Platform))
    {
    }

    public MainView(Shell shell)
    {
        _shell = shell;
        DataContext = shell;
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
            Classes.Set("narrow", Bounds.Width < Narrow);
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
        var top = TopLevel.GetTopLevel(this)!;
        top.BackRequested += BackRequested;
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
        if (e.RootVisual is TopLevel top)
            top.BackRequested -= BackRequested;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key is Key.Escape)
            e.Handled = _shell.Back();
    }

    private void BackRequested(object? sender, RoutedEventArgs e) => e.Handled = _shell.Back();

    private void Activated(object? sender, ActivatedEventArgs e) => _ = _shell.Start.ResumedAsync();

    private void CloseWindow() => (TopLevel.GetTopLevel(this) as Window)?.Close();

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e) => UpdateEffects();

    private void ShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Shell.Dialog))
            MoveFocus();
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
    }
}
