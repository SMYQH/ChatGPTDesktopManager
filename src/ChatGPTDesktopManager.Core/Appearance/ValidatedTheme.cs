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
}
