using Avalonia;
using Avalonia.Controls;

namespace Sukod.UI.Controls;

public enum FieldTone
{
    Violet,
    Blue,
    Teal,
    Ember,
}

/// <summary>A card in a deep colour with light clouds at its rim. For white text only.</summary>
public class ColourField : ContentControl
{
    public static readonly StyledProperty<FieldTone> ToneProperty = AvaloniaProperty.Register<ColourField, FieldTone>(nameof(Tone));

    public FieldTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }
}
