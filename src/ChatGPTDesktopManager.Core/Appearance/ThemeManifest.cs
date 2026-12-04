using System.Text.RegularExpressions;

namespace ChatGPTDesktopManager.Core.Appearance;

public sealed partial record ThemeManifest(
    int SchemaVersion, string Id, string Name, string Css, string? Wallpaper)
{
    public const int CurrentSchema = 1;

    public void Validate()
    {
        if (SchemaVersion != CurrentSchema || !IsIdentifier(Id)
            || string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || Name.Any(char.IsControl)
            || Css is null)
            throw new InvalidDataException("Invalid theme manifest.");

        if (Wallpaper is not null && !IsWallpaperPath(Wallpaper))
            throw new InvalidDataException("Invalid wallpaper path.");

        SafeThemeCss.Validate(Css);
    }

    public static bool IsIdentifier(string? value) =>
        value is not null && value.Length <= 64 && IdentifierPattern().IsMatch(value);

    public static bool IsWallpaperPath(string path) =>
        path.Length <= 128 && WallpaperPattern().IsMatch(path);

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\Aassets/[a-z0-9][a-z0-9-]{0,63}\.(png|jpg|jpeg)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex WallpaperPattern();
}
