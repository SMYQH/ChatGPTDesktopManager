using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public sealed class ThemeLibrary(IThemeArchiveImporter importer, IThemeStore store)
{
    public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken cancellationToken) =>
        store.ListAsync(cancellationToken);

    public Task<ValidatedTheme> LoadAsync(string id, CancellationToken cancellationToken) =>
        store.LoadAsync(id, cancellationToken);

    public async Task<ThemeManifest> ImportArchiveAsync(Stream archive, CancellationToken cancellationToken)
    {
        var theme = await importer.ImportAsync(archive, cancellationToken).ConfigureAwait(false);
        await store.SaveAsync(theme, cancellationToken).ConfigureAwait(false);
        return theme.Manifest;
    }

    public async Task<ThemeManifest> ImportWallpaperAsync(Stream image, string name, CancellationToken cancellationToken)
    {
        var theme = await importer.ImportWallpaperAsync(image, name, cancellationToken).ConfigureAwait(false);
        await store.SaveAsync(theme, cancellationToken).ConfigureAwait(false);
        return theme.Manifest;
    }
}
