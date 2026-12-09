using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

/// <summary>
/// Keeps the transparency chosen for one theme. A missing entry means the theme follows
/// <see cref="WallpaperTransparency.Default"/>.
/// </summary>
public interface IWallpaperTransparencyStore
{
    Task<int?> ReadAsync(string themeId, CancellationToken cancellationToken);

    /// <summary>Stores the value for the theme, or removes it when <paramref name="transparency"/> is null.</summary>
    Task WriteAsync(string themeId, int? transparency, CancellationToken cancellationToken);
}
