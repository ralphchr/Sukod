using Avalonia;
using Avalonia.Controls;
using Sukod.UI.Controls;

namespace Sukod.UI;

public partial class MainView : UserControl
{
    public MainView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GlassSpeed.Measured += UpdateGlass;
        UpdateGlass();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        GlassSpeed.Measured -= UpdateGlass;
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateGlass() => Glass.SetLevel(this, GlassSpeed.BestLevel);
}
