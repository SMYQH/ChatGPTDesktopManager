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

    [Fact]
    public async Task CancelledWallpaperImportLeavesLibraryUnchanged()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new MemoryStore();
        var importer = new WaitingImporter();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(importer, store));
        using var image = new MemoryStream();

        var importing = viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await importer.Started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.True(viewModel.CanCancel);

        viewModel.CancelOperation();
        await importing.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal("ThemeOperationCancelled", viewModel.StatusKey);
        Assert.False(viewModel.CanCancel);
        Assert.False(viewModel.IsBusy);
        Assert.Null(store.Theme);
    }

    private sealed class WaitingImporter : IThemeArchiveImporter
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ValidatedTheme> ImportAsync(Stream archive, CancellationToken token) => throw new NotSupportedException();

        public async Task<ValidatedTheme> ImportWallpaperAsync(Stream image, string name, CancellationToken token)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }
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
