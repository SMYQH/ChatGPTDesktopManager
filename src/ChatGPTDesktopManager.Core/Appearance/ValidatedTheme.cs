namespace ChatGPTDesktopManager.Core.Appearance;

public sealed class ValidatedTheme
{
    internal ValidatedTheme(ThemeManifest manifest, ReadOnlyMemory<byte> wallpaperBytes)
    {
        Manifest = manifest;
        WallpaperBytes = wallpaperBytes;
    }

    public ThemeManifest Manifest { get; }
    public ReadOnlyMemory<byte> WallpaperBytes { get; }
    public ThemePalette? Palette { get; private init; }

    public ValidatedTheme WithPalette(ThemePalette? palette) =>
        Palette == palette ? this : new(Manifest, WallpaperBytes) { Palette = palette };

    public static ValidatedTheme FromPalette(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var manifest = new ThemeManifest(ThemeManifest.CurrentSchema, palette.Id, palette.Id, "", null);
        return new ValidatedTheme(manifest, ReadOnlyMemory<byte>.Empty) { Palette = palette };
    }
}
