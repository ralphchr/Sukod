namespace Sukod.UI;

/// <summary>User settings, kept in the app's private folder.</summary>
public sealed class Settings(string folder) : Observable
{
    // shortcut: one marker file per yes-or-no setting; use a real settings file once there are other kinds
    private readonly string _reducedMarker = Path.Combine(folder, "reduced-effects");
    private bool _reduceEffects = File.Exists(Path.Combine(folder, "reduced-effects"));

    /// <summary>Solid panels and no animation.</summary>
    public bool ReduceEffects
    {
        get => _reduceEffects;
        set
        {
            if (!Set(ref _reduceEffects, value))
                return;
            try
            {
                Directory.CreateDirectory(folder);
                if (value)
                    File.WriteAllBytes(_reducedMarker, []);
                else
                    File.Delete(_reducedMarker);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // still applies until the app closes
            }
        }
    }
}
