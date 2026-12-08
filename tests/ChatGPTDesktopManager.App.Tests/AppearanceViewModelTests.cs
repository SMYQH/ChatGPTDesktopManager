using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Diagnostics;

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
        Assert.Equal("ThemeImported", viewModel.LibraryStatusKey);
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
        Assert.Equal("ThemeOperationCancelled", viewModel.LibraryStatusKey);
        Assert.False(viewModel.CanCancel);
        Assert.False(viewModel.IsBusy);
        Assert.Null(store.Theme);
    }

    [Theory]
    [InlineData(CdpCapability.OfficialAppUnavailable, "ThemeOfficialAppUnavailable", "start-app-unavailable")]
    [InlineData(CdpCapability.AppActivationFailed, "ThemeActivationFailed", "start-activation-failed")]
    [InlineData(CdpCapability.ProcessUnverified, "ThemeProcessUnverified", "start-process-unverified")]
    [InlineData(CdpCapability.NoVerifiedListener, "ThemeListenerUnverified", "start-listener-unverified")]
    [InlineData(CdpCapability.DebugLaunchDenied, "ThemeDebugLaunchDenied", "start-debug-launch-denied")]
    [InlineData(CdpCapability.RendererUnverified, "ThemeUnavailable", "start-renderer-unverified")]
    [InlineData(CdpCapability.UnsupportedDefaultProfile, "ThemeUnavailable", "start-profile-unsupported")]
    public async Task ExportIdentifiesTheStartupFailureAndTheApplyFailure(CdpCapability failure, string status, string startEvent)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var session = new ThemeApplicationService(new UnavailableRenderer(failure));
            var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
                session, log);

            await viewModel.StartSessionAsync(consent: true);
            Assert.Equal(status, viewModel.SessionStatusKey);
            await viewModel.ApplyAsync();
            await log.WriteAsync(new DiagnosticEvent(DateTimeOffset.UtcNow, "appearance", "start-private-detail"), token);
            await log.WriteAsync(new DiagnosticEvent(DateTimeOffset.UtcNow, "appearance", "failed"), token);

            var lines = (await log.ExportSanitizedAsync(token)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(["start-started", startEvent, "apply-started", "apply-failed", "failed"],
                lines.Select(line => line.Split('\t')[2]));
            Assert.Contains(lines, line => line.Contains("\t" + startEvent + "\tduration-ms=", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StartingTheSessionAppliesTheSelectedWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer));
        await using var image = new MemoryStream(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII="));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        Assert.Null(renderer.Theme);
        await viewModel.StartSessionAsync(consent: true, useWallpaperProfile: true);

        Assert.Equal(viewModel.Selected?.Id, renderer.Theme?.Manifest.Id);
        Assert.Equal("ThemeApplied", viewModel.SessionStatusKey);
        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
    }

    [Fact]
    public async Task LibraryRefreshKeepsTheSessionFailureVisible()
    {
        var session = new ThemeApplicationService(new UnavailableRenderer(CdpCapability.RendererUnverified));
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()), session);

        await viewModel.StartSessionAsync(consent: true);
        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal("ThemeUnavailable", viewModel.SessionStatusKey);
        Assert.Equal("ThemeEmpty", viewModel.LibraryStatusKey);
    }

    [Fact]
    public async Task OpeningTheLibraryShowsRecoveryForAnUnconfirmedDebugger()
    {
        var renderer = new UnavailableRenderer(CdpCapability.RendererUnverified, CdpPortStatus.ClosureUnconfirmed);
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer));

        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal("ThemeRestorePending", viewModel.SessionStatusKey);
    }

    [Theory]
    [InlineData(CdpCapability.OfficialAppUnavailable, null)]
    [InlineData(CdpCapability.RendererUnverified, "ThemeUnavailable")]
    public async Task ConfirmedInstallationClearsOnlyTheInstallHint(CdpCapability failure, string? remainingStatus)
    {
        var session = new ThemeApplicationService(new UnavailableRenderer(failure));
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()), session);

        await viewModel.StartSessionAsync(consent: true);
        viewModel.ReportChatGptInstalled();

        Assert.Equal(remainingStatus, viewModel.SessionStatusKey);
    }

    [Fact]
    public async Task MissingLocalThemeReportsTheFileErrorAndExportsItsStage()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(Path.Combine(directory.FullName, "Themes"), importer);
            var session = new ThemeApplicationService(new UnavailableRenderer(CdpCapability.NoVerifiedListener));
            var viewModel = new AppearanceViewModel(new ThemeLibrary(importer, store), session, log)
            {
                Selected = new ThemeManifest(1, "one", "One", "", "assets/one.png")
            };

            await viewModel.ApplyAsync();

            Assert.Equal("ThemeReadFailed", viewModel.SessionStatusKey);
            Assert.Contains("\tappearance\tapply-theme-unreadable", await log.ExportSanitizedAsync(token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class UnavailableRenderer(CdpCapability failure,
        CdpPortStatus portStatus = CdpPortStatus.Closed) : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost { add { } remove { } }
        public CdpPortStatus PortStatus => portStatus;

        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false) =>
            Task.FromResult(new RendererConnectionResult(failure, PortStatus));

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class ReadyRenderer : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost { add { } remove { } }
        public CdpPortStatus PortStatus { get; private set; }
        public ValidatedTheme? Theme { get; private set; }

        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            PortStatus = CdpPortStatus.Open;
            return Task.FromResult(new RendererConnectionResult(CdpCapability.Started, PortStatus));
        }

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, CancellationToken token)
        {
            Theme = theme;
            return Task.FromResult(ThemeChangeResult.Completed);
        }

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => throw new NotSupportedException();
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
