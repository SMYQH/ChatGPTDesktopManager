using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public sealed class ThemeAlreadyExistsException() : IOException("The theme ID is already in the library.");

public interface IThemeStore
{
    Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken cancellationToken);
    Task<ValidatedTheme> LoadAsync(string id, CancellationToken cancellationToken);
    Task SaveAsync(ValidatedTheme theme, CancellationToken cancellationToken);
}
