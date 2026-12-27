using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Sukod.UI.Controls;

/// <summary>Scrolls a whole page. The page's own margins are the parts that lie behind the floating bar.</summary>
public sealed class PageScroller : ScrollViewer
{
    // the arrow keys of a list don't make the focus of the next row visible, so that alone doesn't tell
    private bool _isUsingKeys;

    public PageScroller()
    {
        ClipToBounds = false;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => _isUsingKeys = false, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private Thickness Bars => (Content as Control)?.Margin ?? default;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // cut only at the top, where a phone has its clock: at the bottom the page runs on behind the gesture bar
        if (e.NameScope.Find<ScrollContentPresenter>("PART_ContentPresenter") is { } presenter)
            (presenter.ClipToBounds, presenter.Clip) = (false, new RectangleGeometry(new Rect(-1000, 0, 100_000, 100_000)));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ContentProperty)
            return;
        (change.OldValue as Control)?.RemoveHandler(RequestBringIntoViewEvent, KeepOffTheBars);
        (change.NewValue as Control)?.AddHandler(RequestBringIntoViewEvent, KeepOffTheBars);
    }

    // only for the keyboard: a page that moves while a button is pressed would lose the click
    private void KeepOffTheBars(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (_isUsingKeys || (e.TargetObject is Control target && target.Classes.Contains(":focus-visible")))
            e.TargetRect = e.TargetRect.Inflate(new Thickness(0, Bars.Top, 0, Bars.Bottom));
    }

    // before a list inside the page takes the page keys, although it has nothing to scroll itself
    private void OnKey(object? sender, KeyEventArgs e)
    {
        _isUsingKeys = true;
        var direction = e.Key switch { Key.PageUp => -1, Key.PageDown => 1, _ => 0 };
        if (direction == 0 || e.Source is not Visual source || !this.IsVisualAncestorOf(source))
            return;
        var step = Math.Max(Viewport.Height - Bars.Top - Bars.Bottom, 40);
        SetCurrentValue(OffsetProperty, Offset.WithY(Math.Clamp(Offset.Y + direction * step, 0, ScrollBarMaximum.Y)));
        e.Handled = true;
    }
}
