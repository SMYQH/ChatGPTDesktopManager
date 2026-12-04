using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public interface IThemeArchiveImporter
{
    Task<ValidatedTheme> ImportAsync(Stream archive, CancellationToken cancellationToken);
    Task<ValidatedTheme> ImportWallpaperAsync(Stream image, string name, CancellationToken cancellationToken);
}
