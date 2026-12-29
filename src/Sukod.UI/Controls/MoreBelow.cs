using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Sukod.UI.Controls;

/// <summary>Lies over the end of something that scrolls, and fades it out while there is more below.</summary>
public class MoreBelow : Border
{
    public static readonly StyledProperty<ScrollViewer?> OfProperty = AvaloniaProperty.Register<MoreBelow, ScrollViewer?>(nameof(Of));

    private bool _isUsingPointer;

    public MoreBelow()
    {
        (Height, VerticalAlignment, IsHitTestVisible, IsVisible) = (28, VerticalAlignment.Bottom, false, false);
        OpacityMask = new ImmutableLinearGradientBrush(
            [new(0, Colors.Transparent), new(1, Colors.Black)], startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
    }

    public ScrollViewer? Of
    {
        get => GetValue(OfProperty);
        set => SetValue(OfProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // set once, together with the view that both are in
        if (change.Property != OfProperty || Of is not { } scroller)
            return;
        scroller.ScrollChanged += (_, _) => IsVisible = scroller.Offset.Y + scroller.Viewport.Height < scroller.Extent.Height - 1;
        scroller.AddHandler(PointerPressedEvent, (_, _) => _isUsingPointer = true, RoutingStrategies.Tunnel);
        scroller.AddHandler(KeyDownEvent, (_, _) => _isUsingPointer = false, RoutingStrategies.Tunnel);
        (scroller.Content as Control)?.AddHandler(RequestBringIntoViewEvent, KeepAbove);
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContentControl.ContentProperty)
                return;
            (e.OldValue as Control)?.RemoveHandler(RequestBringIntoViewEvent, KeepAbove);
            (e.NewValue as Control)?.AddHandler(RequestBringIntoViewEvent, KeepAbove);
        };
    }

    // not for the pointer: with a row that moves, the second click of a double click would hit another one
    private void KeepAbove(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (!_isUsingPointer)
            e.TargetRect = e.TargetRect.Inflate(new Thickness(0, 0, 0, Height));
    }
}
