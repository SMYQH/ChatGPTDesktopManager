namespace ChatGPTDesktopManager.Core.Appearance;

public sealed record ThemeManifest(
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

    public static bool IsIdentifier(string? value) => IsIdentifier(value.AsSpan());

    public static bool IsWallpaperPath(string path)
    {
        const string prefix = "assets/";
        if (path.Length > 128 || !path.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var file = path.AsSpan(prefix.Length);
        var dot = file.IndexOf('.');
        return dot > 0 && IsIdentifier(file[..dot]) && file[(dot + 1)..] is "png" or "jpg" or "jpeg";
    }

    private static bool IsIdentifier(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > 64 || !IsLowercaseLetterOrDigit(value[0]))
            return false;
        foreach (var character in value[1..])
        {
            if (character != '-' && !IsLowercaseLetterOrDigit(character))
                return false;
        }
        return true;
    }

    private static bool IsLowercaseLetterOrDigit(char character) =>
        character is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
