using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public enum ThemeChangeResult
{
    Failed,
    Completed,
    // The renderer checked for a wallpaper surface before changing its stylesheet.
    WallpaperSurfaceUnavailable
}

public interface IChatGptRendererSession
{
    event EventHandler? ConnectionLost;
    CdpPortStatus PortStatus { get; }
    Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken, bool useWallpaperProfile = false);
    Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, CancellationToken cancellationToken);
    Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken);
}
