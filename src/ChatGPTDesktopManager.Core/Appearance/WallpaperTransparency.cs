namespace ChatGPTDesktopManager.Core.Appearance;

/// <summary>
/// The wallpaper transparency model. The value is the share of the wallpaper that stays visible
/// behind the single surface layer: 0 keeps the surface opaque and 100 removes it completely.
/// </summary>
public static class WallpaperTransparency
{
    public const int Minimum = 0;
    public const int Maximum = 100;
    public const int Default = 30;

    public static bool IsValid(int value) => value is >= Minimum and <= Maximum;

    public static int EnsureValid(int value) => IsValid(value)
        ? value
        : throw new ArgumentOutOfRangeException(nameof(value), value,
            "The wallpaper transparency must be between 0 and 100.");

    /// <summary>The share of the surface colour that the single panel layer keeps.</summary>
    public static int SurfacePercent(int transparency) => 100 - EnsureValid(transparency);
}
