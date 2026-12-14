using System.IO.Compression;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Diagnostics;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class AppearanceViewModelTests
{
    private const string WallpaperPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII=";

    [Theory]
    [InlineData(true, "ThemeWallpaperInvalid", "wallpaper-import-invalid")]
    [InlineData(false, "ThemeArchiveInvalid", "theme-import-invalid")]
    public async Task Invalid_imports_identify_file_type_without_logging_names(bool wallpaper, string key, string outcome)
    {
        var log = new RecordingDiagnosticLog();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            diagnostics: log);
        using var invalid = new MemoryStream("private"u8.ToArray());
        await model.ImportAsync(invalid, "private", wallpaper, TestContext.Current.CancellationToken);
        Assert.Equal(key, model.LibraryStatusKey);
        Assert.Equal(outcome, log.Entries.Last().EventName);
        Assert.DoesNotContain("private", string.Join(" ", log.Entries));
        Assert.Empty(model.Themes);
    }

    [Fact]
    public async Task Reimporting_a_theme_id_preserves_the_original_and_reports_a_conflict()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(root.FullName, importer);
            var log = new LocalDiagnosticLog(root.FullName);
            var model = new AppearanceViewModel(new ThemeLibrary(importer, store), diagnostics: log);
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                writer.Write("""{"schemaVersion":1,"id":"private-theme","name":"Private","css":"body { color: #123; }"}""");
            }
            archive.Position = 0;
            await model.ImportAsync(archive, "private", false, token);
            Assert.Equal("ThemeImported", model.LibraryStatusKey);
            var path = Path.Combine(root.FullName, "private-theme.zip");
            var original = await File.ReadAllBytesAsync(path, token);
            using var duplicate = new MemoryStream(original);
            await model.ImportAsync(duplicate, "private", false, token);
            Assert.Equal("ThemeAlreadyExists", model.LibraryStatusKey);
            Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
            Assert.Empty(Directory.EnumerateFiles(root.FullName, "*.part"));
            var export = await log.ExportSanitizedAsync(token);
            Assert.Contains("theme-import-conflict", export);
            Assert.DoesNotContain("private", export);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task ImportSelectsWallpaperForPreviewOnly()
    {
        var store = new MemoryStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store));
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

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
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        Assert.Null(renderer.Theme);
        await viewModel.StartSessionAsync(consent: true);

        Assert.False(renderer.UsesWallpaperProfile);
        Assert.Equal(viewModel.Selected?.Id, renderer.Theme?.Manifest.Id);
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
        Assert.Equal("ThemeApplied", viewModel.SessionStatusKey);
        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
    }

    [Fact]
    public async Task TransparencyIsStoredPerThemeAndAppliedToTheSession()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        Assert.Equal(WallpaperTransparency.Default, viewModel.Transparency);
        Assert.True(viewModel.FollowsDefault);
        await viewModel.StartSessionAsync(consent: true);
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);

        viewModel.ChooseTransparency(60);
        Assert.False(viewModel.FollowsDefault);
        await viewModel.CommitTransparencyAsync();

        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(60, renderer.Transparency);

        await viewModel.ResetTransparencyAsync();

        Assert.Null(await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(WallpaperTransparency.Default, viewModel.Transparency);
        Assert.True(viewModel.FollowsDefault);
        Assert.Equal(2, renderer.TintWrites);
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
    }

    [Fact]
    public async Task AdjustingAnotherWallpaperDoesNotTintTheAppliedWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var firstImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await using var secondImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(firstImage, "First", wallpaper: true, token);
        var first = viewModel.Selected!;
        await viewModel.ImportAsync(secondImage, "Second", wallpaper: true, token);
        var second = viewModel.Selected!;

        viewModel.Selected = first;
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);
        await viewModel.CommitTransparencyAsync();
        viewModel.Selected = second;

        Assert.Equal(WallpaperTransparency.Default, viewModel.Transparency);
        Assert.True(viewModel.FollowsDefault);
        viewModel.ChooseTransparency(20);
        await viewModel.CommitTransparencyAsync();

        Assert.Equal(60, await transparency.ReadAsync(first.Id, token));
        Assert.Equal(20, await transparency.ReadAsync(second.Id, token));
        Assert.Equal(first.Id, renderer.Theme?.Manifest.Id);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
    }

    [Fact]
    public async Task DeferredTransparencyChoiceKeepsItsTheme()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var firstImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await using var secondImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(firstImage, "First", wallpaper: true, token);
        var first = viewModel.Selected!;
        await viewModel.ImportAsync(secondImage, "Second", wallpaper: true, token);
        var second = viewModel.Selected!;

        viewModel.Selected = first;
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);
        viewModel.Selected = second;

        await viewModel.CommitPendingTransparencyAsync();
        await viewModel.CommitPendingTransparencyAsync();

        Assert.Equal(60, await transparency.ReadAsync(first.Id, token));
        Assert.Null(await transparency.ReadAsync(second.Id, token));
        Assert.Equal(1, transparency.Writes);
        Assert.Equal(first.Id, renderer.Theme?.Manifest.Id);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(WallpaperTransparency.Default, viewModel.Transparency);
        Assert.True(viewModel.FollowsDefault);
    }

    [Fact]
    public async Task DeferredTransparencyChoicesKeepBothThemesWhileAnotherCommitIsInFlight()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new BlockingThemeTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var firstImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await using var secondImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(firstImage, "First", wallpaper: true, token);
        var first = viewModel.Selected!;
        await viewModel.ImportAsync(secondImage, "Second", wallpaper: true, token);
        var second = viewModel.Selected!;

        viewModel.Selected = first;
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(10);
        var committing = viewModel.CommitTransparencyAsync();
        await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        viewModel.ChooseTransparency(60);
        viewModel.Selected = second;
        var flushing = viewModel.CommitPendingTransparencyAsync();
        viewModel.ChooseTransparency(20);
        transparency.ContinueWrite.TrySetResult();

        await committing.WaitAsync(TimeSpan.FromSeconds(2), token);
        await flushing.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(60, await transparency.ReadAsync(first.Id, token));
        Assert.Equal(20, await transparency.ReadAsync(second.Id, token));
        Assert.Equal(first.Id, renderer.Theme?.Manifest.Id);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
    }

    [Fact]
    public async Task ReselectingAThemeKeepsItsQueuedTransparencyChoice()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new MemoryStore();
        var transparency = new BlockingThemeTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            null, null, transparency);
        await using var firstImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await using var secondImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(firstImage, "First", wallpaper: true, token);
        var first = viewModel.Selected!;
        await viewModel.ImportAsync(secondImage, "Second", wallpaper: true, token);
        var second = viewModel.Selected!;

        viewModel.Selected = first;
        viewModel.ChooseTransparency(10);
        var committing = viewModel.CommitTransparencyAsync();
        await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        viewModel.ChooseTransparency(60);
        viewModel.Selected = second;
        viewModel.ChooseTransparency(20);
        viewModel.Selected = first;

        Assert.Equal(60, viewModel.Transparency);
        Assert.False(viewModel.FollowsDefault);

        transparency.ContinueWrite.TrySetResult();
        await committing.WaitAsync(TimeSpan.FromSeconds(2), token);
        await viewModel.CommitPendingTransparencyAsync();
        Assert.Equal(60, await transparency.ReadAsync(first.Id, token));
        Assert.Equal(20, await transparency.ReadAsync(second.Id, token));
        Assert.Equal(60, viewModel.Transparency);
    }

    [Fact]
    public async Task ReselectingAThemeKeepsItsChoiceWhenTheQueuedSaveFails()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new MemoryStore();
        var transparency = new BlockingThemeTransparencyStore { FailWrites = true };
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            null, null, transparency);
        await using var firstImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await using var secondImage = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(firstImage, "First", wallpaper: true, token);
        var first = viewModel.Selected!;
        await viewModel.ImportAsync(secondImage, "Second", wallpaper: true, token);
        var second = viewModel.Selected!;

        viewModel.Selected = first;
        viewModel.ChooseTransparency(10);
        var committing = viewModel.CommitTransparencyAsync();
        await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        viewModel.ChooseTransparency(60);
        var flushing = viewModel.CommitPendingTransparencyAsync();
        viewModel.Selected = second;
        viewModel.Selected = first;
        transparency.ContinueWrite.TrySetResult();

        await committing.WaitAsync(TimeSpan.FromSeconds(2), token);
        await flushing.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(60, viewModel.Transparency);
        Assert.False(viewModel.FollowsDefault);
        Assert.Equal("ThemeTransparencySaveFailed", viewModel.LibraryStatusKey);
    }

    [Fact]
    public async Task SessionChangesCommitDeferredTransparencyFirst()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);

        await viewModel.PauseAsync();

        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(ThemeApplicationState.Paused, viewModel.SessionState);
        await viewModel.ResumeAsync();
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
    }

    [Fact]
    public async Task SessionChangesWaitForAnInFlightTransparencyCommit()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new BlockingWriteTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);
        var committing = viewModel.CommitPendingTransparencyAsync();
        await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        var pausing = viewModel.PauseAsync();

        try
        {
            Assert.False(pausing.IsCompleted);
            Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
        }
        finally
        {
            transparency.ContinueWrite.TrySetResult();
        }
        await committing.WaitAsync(TimeSpan.FromSeconds(2), token);
        await pausing.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(60, transparency.Value);
        Assert.Equal(ThemeApplicationState.Paused, viewModel.SessionState);
    }

    [Fact]
    public async Task LiveSliderCommitFinishesWithMatchingStoredAndRenderedTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        var tintStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishTint = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new ReadyRenderer
        {
            BeforeCompletingTint = async cancellationToken =>
            {
                tintStarted.TrySetResult();
                await finishTint.Task.WaitAsync(cancellationToken);
            }
        };
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);

        var committing = viewModel.CommitPendingTransparencyAsync();
        try
        {
            await tintStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.True(viewModel.IsBusy);
            Assert.False(viewModel.CanCancel);
            viewModel.CancelOperation();
        }
        finally
        {
            finishTint.TrySetResult();
            await committing.WaitAsync(TimeSpan.FromSeconds(2), token);
        }

        Assert.Equal(60, viewModel.Transparency);
        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
        Assert.Equal(CdpPortStatus.Open, viewModel.PortStatus);
    }

    [Fact]
    public async Task SavedTransparencyCanBeReappliedWhenTheLiveTintIsUnconfirmed()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var transparency = new MemoryTransparencyStore();
        var log = new RecordingDiagnosticLog();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), log, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        renderer.RejectNextTint = true;
        viewModel.ChooseTransparency(60);

        await viewModel.CommitPendingTransparencyAsync();

        Assert.Equal("ThemeTransparencySavedNotApplied", viewModel.SessionStatusKey);
        Assert.Equal(60, viewModel.Transparency);
        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
        Assert.Equal(CdpPortStatus.Open, viewModel.PortStatus);
        Assert.Contains(log.Entries, entry => entry.Feature == "appearance" && entry.EventName == "transparency-failed");

        await viewModel.ApplyAsync();

        Assert.Equal("ThemeApplied", viewModel.SessionStatusKey);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.StartCalls);
    }

    [Fact]
    public async Task ResumeUsesSavedTransparencyAfterTheLiveTintIsUnconfirmed()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        renderer.RejectNextTint = true;
        viewModel.ChooseTransparency(60);
        await viewModel.CommitPendingTransparencyAsync();
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));

        await viewModel.PauseAsync();
        Assert.Equal(ThemeApplicationState.Paused, viewModel.SessionState);
        await viewModel.ResumeAsync();

        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.StartCalls);
    }

    [Fact]
    public async Task FailedLiveRestoreCanBeRetriedInTheSameSession()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer
        {
            RestoreResults = new Queue<RendererRestoreResult>([
                new(false, CdpPortStatus.Open),
                new(true, CdpPortStatus.Open)])
        };
        var log = new RecordingDiagnosticLog();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), log);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);

        await viewModel.RestoreAsync();

        Assert.Equal("ThemeRestoreRetry", viewModel.SessionStatusKey);
        Assert.Equal(ThemeApplicationState.Failed, viewModel.SessionState);
        Assert.Equal(CdpPortStatus.Open, viewModel.PortStatus);
        Assert.Equal(1, renderer.StartCalls);
        Assert.Equal(1, renderer.RestoreCalls);
        Assert.Contains(log.Entries, entry => entry.Feature == "appearance" && entry.EventName == "restore-failed");

        await viewModel.RestoreAsync();

        Assert.Equal("ThemeRestoredConnected", viewModel.SessionStatusKey);
        Assert.Equal(ThemeApplicationState.NoTheme, viewModel.SessionState);
        Assert.Equal(CdpPortStatus.Open, viewModel.PortStatus);
        Assert.Equal(1, renderer.StartCalls);
        Assert.Equal(2, renderer.RestoreCalls);
        Assert.Contains(log.Entries, entry => entry.Feature == "appearance" && entry.EventName == "restore-pending");
    }

    [Fact]
    public async Task CancelledRestoreKeepsDeferredTransparencyInSyncWithTheLiveWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        var restoreStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new ReadyRenderer { WaitBeforeRestore = restoreStarted };
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);

        var restoring = viewModel.RestoreAsync();
        try
        {
            await restoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            // Simulate the slider debounce firing while the renderer checks for ChatGPT processes.
            await viewModel.CommitPendingTransparencyAsync().WaitAsync(TimeSpan.FromSeconds(2), token);
        }
        finally
        {
            viewModel.CancelOperation();
            await restoring.WaitAsync(TimeSpan.FromSeconds(2), token);
        }

        Assert.Equal(60, viewModel.Transparency);
        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(ThemeApplicationState.Applied, viewModel.SessionState);
        Assert.Equal(CdpPortStatus.Open, viewModel.PortStatus);
        Assert.Equal("ThemeOperationCancelledWithDebugger", viewModel.SessionStatusKey);
    }

    [Fact]
    public async Task LibraryRefreshCommitsDeferredTransparencyBeforeItStarts()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            new ThemeApplicationService(renderer), null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.ChooseTransparency(60);

        await viewModel.RefreshAsync(token);

        Assert.Equal(60, await transparency.ReadAsync(viewModel.Selected!.Id, token));
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
    }

    [Fact]
    public async Task ApplyingWaitsForTheSelectedTransparencyRead()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var store = new MemoryStore();
        var importer = new SafeThemeArchiveImporter();
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await store.SaveAsync(await importer.ImportWallpaperAsync(image, "Wallpaper", token), token);
        var transparency = new BlockingTransparencyStore(55);
        var viewModel = new AppearanceViewModel(new ThemeLibrary(importer, store),
            new ThemeApplicationService(renderer), null, transparency);

        await viewModel.RefreshAsync(token);
        await viewModel.StartSessionAsync(consent: true);
        viewModel.Selected = viewModel.Themes[0];
        await transparency.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        var applying = viewModel.ApplyAsync();

        try
        {
            Assert.False(applying.IsCompleted);
        }
        finally
        {
            transparency.ContinueRead.TrySetResult();
        }
        await applying.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(55, renderer.Transparency);
    }

    [Fact]
    public async Task SupersededTransparencyReadKeepsLatestSelectionLoading()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(2);
        var previous = new ThemeManifest(1, "previous", "Previous", "", "assets/previous.png");
        var superseded = new ThemeManifest(1, "superseded", "Superseded", "", "assets/superseded.png");
        var latest = new ThemeManifest(1, "latest", "Latest", "", "assets/latest.png");
        var supersededRead = new BlockingTransparencyStore(55);
        var latestRead = new BlockingTransparencyStore(80);
        var transparency = new MemoryTransparencyStore((id, cancellationToken) => id switch
        {
            "superseded" => supersededRead.ReadAsync(id, cancellationToken),
            "latest" => latestRead.ReadAsync(id, cancellationToken),
            _ => null
        });
        await transparency.WriteAsync(previous.Id, 40, token);
        var library = new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore());
        var viewModel = new AppearanceViewModel(library, transparencyStore: transparency) { Selected = previous };
        Assert.Equal(40, viewModel.Transparency);
        Assert.False(viewModel.IsTransparencyLoading);

        var loadingFinished = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AppearanceViewModel.IsTransparencyLoading) && !viewModel.IsTransparencyLoading)
                loadingFinished.TrySetResult(viewModel.Transparency);
        };

        try
        {
            viewModel.Selected = superseded;
            Assert.True(viewModel.IsTransparencyLoading);
            await supersededRead.ReadStarted.Task.WaitAsync(timeout, token);

            viewModel.Selected = latest;
            Assert.True(viewModel.IsTransparencyLoading);
            supersededRead.ContinueRead.SetResult();
            await latestRead.ReadStarted.Task.WaitAsync(timeout, token);

            Assert.True(viewModel.IsTransparencyLoading);
            Assert.False(loadingFinished.Task.IsCompleted);
        }
        finally
        {
            supersededRead.ContinueRead.TrySetResult();
            latestRead.ContinueRead.TrySetResult();
        }

        Assert.Equal(80, await loadingFinished.Task.WaitAsync(timeout, token));
        Assert.False(viewModel.IsTransparencyLoading);
    }

    [Fact]
    public async Task SelectingAThemeLoadsItsStoredTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new MemoryStore();
        var transparency = new MemoryTransparencyStore();
        var library = new ThemeLibrary(new SafeThemeArchiveImporter(), store);
        var first = new AppearanceViewModel(library, null, null, transparency);
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

        await first.ImportAsync(image, "Wallpaper", wallpaper: true, token);
        var id = first.Selected!.Id;
        Assert.Equal(WallpaperTransparency.Default, first.Transparency);
        Assert.True(first.FollowsDefault);
        Assert.True(first.CanAdjustTransparency);

        await transparency.WriteAsync(id, 55, token);
        var second = new AppearanceViewModel(library, null, null, transparency);
        await second.RefreshAsync(token);
        second.Selected = second.Themes[0];

        Assert.Equal(55, second.Transparency);
        Assert.False(second.FollowsDefault);
    }

    [Fact]
    public async Task UnrenderedWallpaperReportsItsOwnStatusAndEvent()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var session = new ThemeApplicationService(new NotRenderedRenderer());
            var viewModel = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
                session, log);
            await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));

            await viewModel.ImportAsync(image, "Wallpaper", wallpaper: true, token);
            await viewModel.StartSessionAsync(consent: true);

            Assert.Equal("ThemeWallpaperNotRendered", viewModel.SessionStatusKey);
            Assert.Contains("\tappearance\tapply-wallpaper-not-rendered", await log.ExportSanitizedAsync(token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class NotRenderedRenderer : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost { add { } remove { } }
        public CdpPortStatus PortStatus { get; private set; }

        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            PortStatus = CdpPortStatus.Open;
            return Task.FromResult(new RendererConnectionResult(CdpCapability.Started, PortStatus));
        }

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token) =>
            Task.FromResult(theme is null ? ThemeChangeResult.Completed : ThemeChangeResult.WallpaperNotRendered);

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token) =>
            Task.FromResult(false);

        public Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token) =>
            Task.FromResult(ThemeChangeResult.WallpaperNotRendered);

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class ReadyRenderer : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost { add { } remove { } }
        public CdpPortStatus PortStatus { get; private set; }
        public ValidatedTheme? Theme { get; private set; }
        public int Transparency { get; private set; }
        public int TintWrites { get; private set; }
        public bool RejectNextTint { get; set; }
        public int StartCalls { get; private set; }
        public bool UsesWallpaperProfile { get; private set; }
        public int RestoreCalls { get; private set; }
        public Func<CancellationToken, Task>? BeforeCompletingTint { get; init; }
        public Queue<RendererRestoreResult>? RestoreResults { get; init; }
        public TaskCompletionSource? WaitBeforeRestore { get; init; }

        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            StartCalls++;
            UsesWallpaperProfile = useWallpaperProfile;
            PortStatus = CdpPortStatus.Open;
            return Task.FromResult(new RendererConnectionResult(CdpCapability.Started, PortStatus));
        }

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token)
        {
            Theme = theme;
            Transparency = transparency;
            return Task.FromResult(ThemeChangeResult.Completed);
        }

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token) =>
            Task.FromResult(Transparency == transparency);

        public async Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token)
        {
            TintWrites++;
            Transparency = transparency;
            if (RejectNextTint)
            {
                RejectNextTint = false;
                return ThemeChangeResult.WallpaperNotRendered;
            }
            if (BeforeCompletingTint is { } complete)
                await complete(token);
            return ThemeChangeResult.Completed;
        }

        public async Task<RendererRestoreResult> RestoreAsync(CancellationToken token)
        {
            RestoreCalls++;
            if (RestoreResults is { } results)
            {
                var result = results.Dequeue();
                PortStatus = result.PortStatus;
                if (result.AppearanceRestored)
                    Theme = null;
                return result;
            }

            if (WaitBeforeRestore is not { } waiting)
                throw new NotSupportedException();

            waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The test must cancel Restore during the process check.");
        }
    }

    private sealed class RecordingDiagnosticLog : IDiagnosticLog
    {
        public List<DiagnosticEvent> Entries { get; } = [];

        public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) => Task.FromResult(string.Empty);
        public Task ClearAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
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

    private sealed class BlockingWriteTransparencyStore : IWallpaperTransparencyStore
    {
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int? Value { get; private set; }

        public Task<int?> ReadAsync(string themeId, CancellationToken token) => Task.FromResult(Value);

        public async Task WriteAsync(string themeId, int? transparency, CancellationToken token)
        {
            WriteStarted.TrySetResult();
            await ContinueWrite.Task;
            Value = transparency;
        }
    }

    private sealed class BlockingThemeTransparencyStore : IWallpaperTransparencyStore
    {
        private readonly Dictionary<string, int> _values = new(StringComparer.Ordinal);

        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailWrites { get; init; }

        public Task<int?> ReadAsync(string themeId, CancellationToken token) =>
            Task.FromResult(_values.TryGetValue(themeId, out var value) ? value : (int?)null);

        public async Task WriteAsync(string themeId, int? transparency, CancellationToken token)
        {
            WriteStarted.TrySetResult();
            await ContinueWrite.Task;
            if (FailWrites)
                throw new IOException();
            if (transparency is { } value)
                _values[themeId] = value;
            else
                _values.Remove(themeId);
        }
    }

    private sealed class BlockingTransparencyStore(int value) : IWallpaperTransparencyStore
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<int?> ReadAsync(string themeId, CancellationToken token)
        {
            ReadStarted.TrySetResult();
            await ContinueRead.Task;
            return value;
        }

        public Task WriteAsync(string themeId, int? transparency, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class MemoryTransparencyStore(Func<string, CancellationToken, Task<int?>?>? readOverride = null)
        : IWallpaperTransparencyStore
    {
        private readonly Dictionary<string, int> _values = new(StringComparer.Ordinal);

        public int Writes { get; private set; }

        public Task<int?> ReadAsync(string themeId, CancellationToken token) =>
            readOverride?.Invoke(themeId, token) ??
            Task.FromResult(_values.TryGetValue(themeId, out var value) ? value : (int?)null);

        public Task WriteAsync(string themeId, int? transparency, CancellationToken token)
        {
            Writes++;
            if (transparency is { } value)
                _values[themeId] = value;
            else
                _values.Remove(themeId);
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryStore : IThemeStore
    {
        private readonly Dictionary<string, ValidatedTheme> _themes = new(StringComparer.Ordinal);

        public ValidatedTheme? Theme { get; private set; }
        public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ThemeManifest>>(_themes.Values.Select(theme => theme.Manifest).ToArray());
        public Task<ValidatedTheme> LoadAsync(string id, CancellationToken token) => Task.FromResult(_themes[id]);
        public Task SaveAsync(ValidatedTheme theme, CancellationToken token)
        {
            Theme = theme;
            _themes[theme.Manifest.Id] = theme;
            return Task.CompletedTask;
        }
    }
}
