using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public enum ThemeChangeResult
{
    Failed,
    Completed,
    // The renderer checked for a wallpaper surface before changing its stylesheet.
    WallpaperSurfaceUnavailable,
    // The renderer accepted the stylesheet but the wallpaper did not paint.
    WallpaperNotRendered
}

public interface IChatGptRendererSession
{
    event EventHandler? ConnectionLost;
    CdpPortStatus PortStatus { get; }
    Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken, bool useWallpaperProfile = false);
    Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken cancellationToken);

    /// <summary>Rewrites only the transparency layer of the wallpaper that is already applied.</summary>
    Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken cancellationToken);

    Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken);
}
