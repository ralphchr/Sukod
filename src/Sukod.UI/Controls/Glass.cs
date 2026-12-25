using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Sukod.UI.Controls;

public enum GlassLevel
{
    /// <summary>Opaque fill, for reduced transparency.</summary>
    Solid,
    /// <summary>Nearly opaque fill without blur, for slow graphics.</summary>
    Translucent,
    /// <summary>Blurred backdrop, bent at the rim.</summary>
    Blur,
}

/// <summary>A floating see-through panel. All levels share the same shape, edge and depth.</summary>
[PseudoClasses(":solid", ":blur")]
public class Glass : ContentControl
{
    /// <summary>Set once on the root. Every glass panel below it follows.</summary>
    public static readonly AttachedProperty<GlassLevel> LevelProperty =
        AvaloniaProperty.RegisterAttached<Glass, StyledElement, GlassLevel>("Level", GlassLevel.Blur, inherits: true);

    public Glass() => UpdateClasses();

    public static GlassLevel GetLevel(StyledElement element) => element.GetValue(LevelProperty);

    public static void SetLevel(StyledElement element, GlassLevel value) => element.SetValue(LevelProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LevelProperty)
            UpdateClasses();
    }

    private void UpdateClasses()
    {
        PseudoClasses.Set(":solid", GetLevel(this) == GlassLevel.Solid);
        PseudoClasses.Set(":blur", GetLevel(this) == GlassLevel.Blur);
    }
}
