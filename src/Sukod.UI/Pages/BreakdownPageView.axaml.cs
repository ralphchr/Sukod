using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Sukod.UI.Pages;

public partial class BreakdownPageView : UserControl
{
    public BreakdownPageView()
    {
        InitializeComponent();
        GroupList.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        GroupList.DoubleTapped += (_, e) =>
        {
            // the scroll bar is part of the list too
            if (e.Source is Control { DataContext: ShareRow })
                (DataContext as BreakdownPage)?.ShowFiles();
        };
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
            return;
        (DataContext as BreakdownPage)?.ShowFiles();
        e.Handled = true;
    }
}
