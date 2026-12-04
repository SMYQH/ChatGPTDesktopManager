using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public interface IThemeStore
{
    Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken cancellationToken);
    Task<ValidatedTheme> LoadAsync(string id, CancellationToken cancellationToken);
    Task SaveAsync(ValidatedTheme theme, CancellationToken cancellationToken);
}
