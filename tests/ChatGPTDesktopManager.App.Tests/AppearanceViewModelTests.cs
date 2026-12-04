using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class AppearanceViewModelTests
{
    [Fact]
    public async Task ImportSelectsWallpaperForPreviewOnly()
    {
        var store = new MemoryStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store));
        await using var image = new MemoryStream(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII="));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, CancellationToken.None);

        Assert.NotNull(viewModel.Selected);
        Assert.Single(viewModel.Themes);
        Assert.Equal("ThemeImported", viewModel.StatusKey);
        Assert.NotEmpty(store.Theme!.WallpaperBytes.ToArray());
    }

    private sealed class MemoryStore : IThemeStore
    {
        public ValidatedTheme? Theme { get; private set; }
        public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ThemeManifest>>(Theme is null ? [] : [Theme.Manifest]);
        public Task<ValidatedTheme> LoadAsync(string id, CancellationToken token) => Task.FromResult(Theme!);
        public Task SaveAsync(ValidatedTheme theme, CancellationToken token)
        {
            Theme = theme;
            return Task.CompletedTask;
        }
    }
}
