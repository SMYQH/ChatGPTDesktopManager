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

    /// <summary>Checks the existing wallpaper and tint without writing either stylesheet.</summary>
    Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken cancellationToken, ThemePalette? palette = null);

    /// <summary>Rewrites only the transparency layer of the wallpaper that is already applied.</summary>
    Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken cancellationToken);

    /// <summary>Honors cancellation before changing the renderer or recovery state.</summary>
    Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken);
}

/// <summary>Coordinates the two explicit close actions and the pinned recovery warning.</summary>
public interface IChatGptSessionLifetime : IChatGptRendererSession
{
    event EventHandler? RecoveryStateChanged;
    Task<ChatGptCloseResult> CloseForEnableAsync();
    Task<RendererRestoreResult> PrepareForExitAsync(bool forceClose);
}
