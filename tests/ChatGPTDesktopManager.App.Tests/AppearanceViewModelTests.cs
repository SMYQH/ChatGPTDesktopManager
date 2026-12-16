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
    public async Task Failed_debugger_start_with_pending_recovery_keeps_the_error_and_shows_the_restore_action()
    {
        var renderer = new ReadyRenderer
        {
            BlockFirstStart = true,
            BlockedCapability = CdpCapability.DebugLaunchDenied,
            BlockedPort = CdpPortStatus.ClosureUnconfirmed,
            RestoreResults = new Queue<RendererRestoreResult>([new(true, CdpPortStatus.Closed)])
        };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), closeForEnable: () => throw new InvalidOperationException());

        await model.StartSessionAsync(consent: true);

        Assert.Equal("ThemeDebugLaunchDenied", model.SessionStatusKey);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Equal("ThemeRecoveryWarning", ShellViewModel.ThemeWarningKey(model.PortStatus, model.SessionStatusKey));
        Assert.Equal("ThemeRecoveryWarning", ShellViewModel.ThemeWarningKey(model.PortStatus, null));
        Assert.Equal("ThemeDebuggerRisk", ShellViewModel.ThemeWarningKey(model.PortStatus, "ThemeStarting"));

        await model.RestoreAsync();
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        await model.StartSessionAsync(consent: true);
        Assert.Equal(CdpPortStatus.Open, model.PortStatus);
        Assert.Equal("ThemePortWarning.Text", ShellViewModel.ThemeWarningKey(model.PortStatus, model.SessionStatusKey));
    }

    [Fact]
    public async Task A_recovery_record_found_during_start_does_not_advertise_an_unavailable_close_action()
    {
        var renderer = new ReadyRenderer { BlockFirstStart = true, BlockedPort = CdpPortStatus.ClosureUnconfirmed };
        var log = new RecordingDiagnosticLog();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), log, closeForEnable: () => throw new InvalidOperationException());
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);

        await model.StartSessionAsync(consent: true);

        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Equal("ThemeRestorePending", model.SessionStatusKey);
        Assert.Contains(log.Entries, entry => entry.EventName == "start-restore-pending");
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(1, renderer.StartCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recovery_detected_during_confirmed_close_disables_retries_until_restore(bool beforeClose)
    {
        var renderer = new ReadyRenderer
        {
            BlockFirstStart = true,
            RestoreResults = new Queue<RendererRestoreResult>([new(true, CdpPortStatus.Closed)])
        };
        var log = new RecordingDiagnosticLog();
        var closeCalls = 0;
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), log, closeForEnable: () =>
            {
                closeCalls++;
                renderer.ReportPendingRecovery();
                return Task.FromResult(ChatGptCloseResult.Unverified);
            });

        await model.StartSessionAsync(consent: true);
        Assert.True(model.CanForceCloseForEnable);
        if (beforeClose)
            renderer.ReportPendingRecovery();
        await model.ForceCloseAndStartAsync(confirmed: true);

        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.Equal("ThemeRestorePending", model.SessionStatusKey);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Contains(log.Entries, entry => entry.EventName == "start-restore-pending");
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(beforeClose ? 0 : 1, closeCalls);
        Assert.Equal(1, renderer.StartCalls);
        await model.RestoreAsync();
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        await model.StartSessionAsync(consent: true);
        Assert.Equal("ThemeStarted", model.SessionStatusKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnableCannotOvertakeLibraryWorkWhileDeferredTransparencySaves(bool import)
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer();
        var transparency = new BlockingThemeTransparencyStore();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), transparencyStore: transparency);
        await using var first = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(first, "First", true, token);
        var original = Assert.Single(model.Themes);
        model.ChooseTransparency(61);
        await using var second = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        var update = import ? model.ImportAsync(second, "Second", true, token) : model.RefreshAsync(token);
        var enable = Task.CompletedTask;
        try
        {
            await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            enable = model.StartSessionAsync(consent: true);
        }
        finally
        {
            transparency.ContinueWrite.TrySetResult();
            await Task.WhenAll(update, enable).WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        Assert.Equal(0, renderer.StartCalls);
        Assert.Null(renderer.Theme);
        Assert.Equal(61, await transparency.ReadAsync(original.Id, token));
        Assert.Equal(import ? "Second" : "First", model.Selected?.Name);
        Assert.False(model.IsBusy);
        await model.StartSessionAsync(consent: true);
        Assert.Equal(model.Selected, renderer.Theme?.Manifest);
    }

    [Fact]
    public async Task CancellingImportDuringDeferredSavePreservesTheSliderChoiceAndOriginalSelection()
    {
        var token = TestContext.Current.CancellationToken;
        var transparency = new BlockingThemeTransparencyStore();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            transparencyStore: transparency);
        await using var first = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(first, "First", true, token);
        var original = Assert.Single(model.Themes);
        model.ChooseTransparency(41);
        await using var second = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        var import = model.ImportAsync(second, "Second", true, token);
        try
        {
            await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            model.CancelOperation();
        }
        finally
        {
            transparency.ContinueWrite.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        Assert.Equal("ThemeOperationCancelled", model.LibraryStatusKey);
        Assert.Equal(0, second.Position);
        Assert.Equal(original, Assert.Single(model.Themes));
        Assert.Equal(original, model.Selected);
        Assert.Equal(41, await transparency.ReadAsync(original.Id, token));
        Assert.False(model.IsBusy);
        Assert.False(model.CanCancel);
    }

    [Fact]
    public async Task ConfirmedCloseGuardsExitAndRetryWhilePendingTintSaves()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer { BlockFirstStart = true };
        var transparency = new BlockingWriteTransparencyStore();
        var closeCalls = 0;
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), transparencyStore: transparency, closeForEnable: () =>
            {
                closeCalls++;
                return Task.FromResult(ChatGptCloseResult.Exited);
            });
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, token);
        await model.StartSessionAsync(consent: true);
        model.ChooseTransparency(61);
        var operation = model.ForceCloseAndStartAsync(true);
        try
        {
            await transparency.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.True(model.IsBusy);
            Assert.False(model.CanForceCloseForEnable);
            Assert.False(model.CanCancel);
            await model.ForceCloseAndStartAsync(true).WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Equal(0, closeCalls);
        }
        finally
        {
            transparency.ContinueWrite.TrySetResult();
            await operation.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        Assert.Equal(1, closeCalls);
        Assert.Equal(61, renderer.Transparency);
        Assert.Equal(61, transparency.Value);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task ConfirmedCloseResumesTheBlockedEnableOnceAndAppliesTheSelection()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer { BlockFirstStart = true };
        var waiting = new TaskCompletionSource<ChatGptCloseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), closeForEnable: () =>
            {
                calls++;
                return waiting.Task;
            });
        using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, token);
        model.ChooseTransparency(64);
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(0, calls);
        await model.StartSessionAsync(consent: true);
        Assert.True(model.CanForceCloseForEnable);
        await model.ForceCloseAndStartAsync(confirmed: false);
        Assert.Equal("ThemeAppMustExit", model.SessionStatusKey);
        Assert.Equal(0, calls);
        Assert.Equal(1, renderer.StartCalls);

        var busyChanges = new List<bool>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.IsBusy))
                busyChanges.Add(model.IsBusy);
        };
        var closing = model.ForceCloseAndStartAsync(confirmed: true);
        Assert.True(model.IsBusy);
        Assert.False(model.CanCancel);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Equal("ThemeClosingForEnable", model.SessionStatusKey);
        await model.ForceCloseAndStartAsync(confirmed: true);
        await model.StartSessionAsync(consent: true);
        Assert.Equal(1, renderer.StartCalls);
        Assert.Equal(1, calls);
        waiting.SetResult(ChatGptCloseResult.Exited);
        await closing.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal([true, false], busyChanges);
        Assert.False(model.IsBusy);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Equal("ThemeApplied", model.SessionStatusKey);
        Assert.Equal(2, renderer.StartCalls);
        Assert.Equal(0, renderer.RestoreCalls);
        Assert.False(renderer.UsesWallpaperProfile);
        Assert.Equal(model.Selected!.Id, renderer.Theme!.Manifest.Id);
        Assert.Equal(64, renderer.Transparency);
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedRetryPreservesRecoveryWhenTheNewConnectionDrops(bool duringLoad)
    {
        var renderer = new ReadyRenderer { BlockFirstStart = true };
        var session = new ThemeApplicationService(renderer);
        var log = new RecordingDiagnosticLog();
        var store = new MemoryStore();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), store),
            session, log, closeForEnable: () => Task.FromResult(ChatGptCloseResult.Exited));
        session.ConnectionLost += (_, _) => model.ReportConnectionLost();
        using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, TestContext.Current.CancellationToken);
        await model.StartSessionAsync(consent: true);
        Assert.True(model.CanForceCloseForEnable);

        if (duringLoad)
            store.BeforeLoad = renderer.Disconnect;
        else
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.SessionStatusKey) && model.SessionStatusKey == "ThemeStarted")
                    renderer.Disconnect();
            };
        await model.ForceCloseAndStartAsync(confirmed: true);

        Assert.Equal(2, renderer.StartCalls);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.Equal(ThemeApplicationState.Failed, model.SessionState);
        Assert.Equal("ThemeConnectionLost", model.SessionStatusKey);
        Assert.Equal(duringLoad, log.Entries.Any(entry => entry.EventName == "apply-started"));
        Assert.Null(renderer.Theme);
        Assert.False(model.CanForceCloseForEnable);
        Assert.False(model.IsBusy);
    }

    [Theory]
    [InlineData(ChatGptCloseResult.DreamSkinActive, "ThemeDreamSkinActive")]
    [InlineData(ChatGptCloseResult.DreamSkinStateUnverified, "ThemeDreamSkinStateUnverified")]
    public async Task A_new_conflict_replaces_the_close_action_with_recovery_guidance(
        ChatGptCloseResult conflict, string message)
    {
        var renderer = new ReadyRenderer { BlockFirstStart = true };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), closeForEnable: () => Task.FromResult(conflict));

        await model.StartSessionAsync(consent: true);
        Assert.True(model.CanForceCloseForEnable);
        await model.ForceCloseAndStartAsync(confirmed: true);

        Assert.Equal(message, model.SessionStatusKey);
        Assert.False(model.CanForceCloseForEnable);
        Assert.False(model.IsBusy);
        Assert.Equal(1, renderer.StartCalls);
    }

    [Theory]
    [InlineData(ChatGptCloseResult.AccessDenied, "ThemeCloseDenied")]
    [InlineData(ChatGptCloseResult.Unverified, "ThemeCloseUnverified")]
    [InlineData(ChatGptCloseResult.StillRunning, "ThemeClosePending")]
    [InlineData(ChatGptCloseResult.Failed, "ThemeCloseFailed")]
    public async Task FailedCloseKeepsRetryInPlaceAndNeverStartsUntilVerified(ChatGptCloseResult failure, string message)
    {
        var renderer = new ReadyRenderer { BlockFirstStart = true };
        var attempts = 0;
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), closeForEnable: () =>
                Task.FromResult(++attempts == 1 ? failure : ChatGptCloseResult.Exited));
        await model.StartSessionAsync(consent: true);
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(message, model.SessionStatusKey);
        Assert.True(model.CanForceCloseForEnable);
        Assert.False(model.IsBusy);
        Assert.Equal(1, renderer.StartCalls);
        await model.ForceCloseAndStartAsync(confirmed: true);
        Assert.Equal(2, renderer.StartCalls);
        Assert.Equal(2, attempts);
        Assert.Equal("ThemeStarted", model.SessionStatusKey);
        Assert.False(model.CanForceCloseForEnable);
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

        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
        viewModel.ChooseTransparency(60);
        Assert.Contains(nameof(AppearanceViewModel.Transparency), notifications);
        Assert.DoesNotContain("SetTransparency", notifications);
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
    public async Task Exit_finds_a_new_record_even_when_the_cached_session_was_closed()
    {
        var renderer = new ReadyRenderer();
        var session = new ThemeApplicationService(renderer);
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()), session);
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        renderer.ReportPendingRecovery();
        await session.PrepareForExitAsync(() => Task.FromResult(new RendererRestoreResult(false, renderer.PortStatus)));
        model.ReportBlockedExit();

        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.Equal("ThemeRestorePending", model.SessionStatusKey);
        Assert.False(model.CanForceCloseForEnable);
    }

    [Fact]
    public async Task Locked_record_after_manager_exit_keeps_the_verified_exit_guidance_when_appearance_opens_late()
    {
        var renderer = new ReadyRenderer
        {
            RestoreResults = new Queue<RendererRestoreResult>([new(true, CdpPortStatus.Closed)])
        };
        renderer.ReportPendingRecovery();
        var session = new ThemeApplicationService(renderer);
        var result = await session.PrepareForExitAsync(renderer.ExitWithLockedRecordAsync);
        Assert.True(result.RecordCleanupFailed);

        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()), session);
        Assert.Equal("ThemeRestoreRecordBlocked", model.SessionStatusKey);
        Assert.Equal("ThemeDebuggerRisk", ShellViewModel.ThemeWarningKey(model.PortStatus, model.SessionStatusKey));
        await model.RestoreAsync();
        Assert.Equal("ThemeRestored", model.SessionStatusKey);
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        Assert.False(session.RecordCleanupFailed);
        Assert.Equal(0, renderer.StartCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Locked_record_after_manager_exit_clears_live_controls_even_without_a_disconnect_event(bool paused)
    {
        var renderer = new ReadyRenderer
        {
            RestoreResults = new Queue<RendererRestoreResult>([new(true, CdpPortStatus.Closed)])
        };
        var session = new ThemeApplicationService(renderer);
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()), session);
        using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, TestContext.Current.CancellationToken);
        await model.StartSessionAsync(consent: true);
        if (paused)
            await model.PauseAsync();
        Assert.Equal(paused ? ThemeApplicationState.Paused : ThemeApplicationState.Applied, model.SessionState);
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var blocked = await session.PrepareForExitAsync(() =>
            Task.FromResult(new RendererRestoreResult(false, CdpPortStatus.Open)));
        model.ReportBlockedExit();
        Assert.False(blocked.AppearanceRestored);
        Assert.Equal(CdpPortStatus.Open, model.PortStatus);
        Assert.Equal(paused ? ThemeApplicationState.Paused : ThemeApplicationState.Applied, model.SessionState);
        Assert.Empty(changed);

        var result = await session.PrepareForExitAsync(renderer.ExitWithLockedRecordAsync);
        model.ReportBlockedExit();
        Assert.True(result.RecordCleanupFailed);
        Assert.Equal(0, renderer.RestoreCalls);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.Equal(ThemeApplicationState.NoTheme, model.SessionState);
        Assert.Contains(nameof(model.PortStatus), changed);
        Assert.Contains(nameof(model.SessionState), changed);
        Assert.Equal("ThemeRestoreRecordBlocked", model.SessionStatusKey);
        model.ReportConnectionLost();
        Assert.Equal("ThemeRestoreRecordBlocked", model.SessionStatusKey);
        Assert.Equal("ThemeDebuggerRisk", ShellViewModel.ThemeWarningKey(model.PortStatus, model.SessionStatusKey));
        await model.RestoreAsync();
        Assert.Equal("ThemeRestored", model.SessionStatusKey);
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        Assert.Equal(1, renderer.StartCalls);
    }

    [Fact]
    public async Task A_locked_recovery_record_after_exit_does_not_ask_for_another_quit()
    {
        var renderer = new ReadyRenderer
        {
            RestoreResults = new Queue<RendererRestoreResult>([
                new(true, CdpPortStatus.ClosureUnconfirmed) { RecordCleanupFailed = true },
                new(true, CdpPortStatus.Closed)])
        };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), closeForEnable: () => throw new InvalidOperationException());
        await model.StartSessionAsync(consent: true);

        await model.RestoreAsync();

        Assert.Equal("ThemeRestoreRecordBlocked", model.SessionStatusKey);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.False(model.CanForceCloseForEnable);
        Assert.Equal("ThemeDebuggerRisk", ShellViewModel.ThemeWarningKey(model.PortStatus, model.SessionStatusKey));
        await model.RestoreAsync();
        Assert.Equal("ThemeRestored", model.SessionStatusKey);
        Assert.Equal(CdpPortStatus.Closed, model.PortStatus);
        Assert.Equal(1, renderer.StartCalls);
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

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token, ThemePalette? palette = null) =>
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

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token, ThemePalette? palette = null) =>
            Task.FromResult(false);

        public Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token) =>
            Task.FromResult(ThemeChangeResult.WallpaperNotRendered);

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => throw new NotSupportedException();
    }

    [Fact]
    public async Task PaletteOnlyPreviewsStayLocalUntilExplicitEnableOrApply()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new ReadyRenderer { RestoreResults = new([new(true, CdpPortStatus.Open)]) };
        var preferences = new PaletteStore { Saved = ThemePalette.Tidepool };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), paletteStore: preferences);

        await model.RefreshAsync(token);
        Assert.Null(model.Selected);
        Assert.True(model.HasSelection);
        Assert.Same(ThemePalette.Tidepool, model.SelectedPalette);
        Assert.False(model.CanAdjustTransparency);
        model.SelectedPalette = ThemePalette.Iris;
        await model.RefreshAsync(token);
        await model.StartSessionAsync(consent: false);
        Assert.Equal(0, renderer.StartCalls);
        Assert.Same(ThemePalette.Tidepool, preferences.Saved);

        await model.StartSessionAsync(consent: true);
        Assert.Equal(1, renderer.StartCalls);
        Assert.Same(ThemePalette.Iris, renderer.Theme!.Palette);
        Assert.True(renderer.Theme.WallpaperBytes.IsEmpty);
        Assert.Same(ThemePalette.Iris, preferences.Saved);
        Assert.False(model.HasDraft);

        await model.PauseAsync();
        model.SelectedPalette = ThemePalette.Ember;
        Assert.True(model.HasDraft);
        Assert.Equal("PaletteDraftPaused", model.DraftStatusKey);
        Assert.Null(renderer.Theme);
        await model.ResumeAsync();
        Assert.True(model.HasDraft);
        Assert.Equal("PaletteDraft.Text", model.DraftStatusKey);
        Assert.Same(ThemePalette.Iris, renderer.Theme!.Palette);
        Assert.Same(ThemePalette.Iris, preferences.Saved);
        await model.ApplyAsync();
        Assert.Same(ThemePalette.Ember, renderer.Theme!.Palette);
        Assert.False(model.HasDraft);
        await model.RestoreAsync();
        Assert.Null(renderer.Theme);
        Assert.Equal(1, renderer.StartCalls);
        Assert.True(model.HasDraft);
        Assert.Same(ThemePalette.Ember, preferences.Saved);
    }

    [Fact]
    public async Task SliderDoesNotCommitThePreviewPaletteAndClearingTheFileLeavesThePaletteAvailable()
    {
        var renderer = new ReadyRenderer();
        var store = new PaletteStore();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), paletteStore: store) { SelectedPalette = ThemePalette.Ember };
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, TestContext.Current.CancellationToken);
        var wallpaper = model.Selected;
        await model.StartSessionAsync(consent: true);
        model.SelectedPalette = ThemePalette.Tidepool;
        model.ChooseTransparency(63);
        await model.CommitPendingTransparencyAsync();
        Assert.Equal(63, renderer.Transparency);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Same(ThemePalette.Ember, renderer.Theme!.Palette);
        Assert.Same(ThemePalette.Ember, store.Saved);
        Assert.True(model.HasDraft);

        model.Selected = null;
        Assert.True(model.HasSelection);
        await model.ApplyAsync();
        Assert.True(renderer.Theme!.WallpaperBytes.IsEmpty);
        Assert.Same(ThemePalette.Tidepool, store.Saved);
        model.SelectedPalette = null;
        Assert.False(model.HasSelection);
        Assert.Equal("PaletteRestoreHint", model.DraftStatusKey);
        Assert.Same(ThemePalette.Tidepool, renderer.Theme!.Palette);
        model.Selected = wallpaper;
        Assert.Equal("PaletteDraft.Text", model.DraftStatusKey);
        await model.ApplyAsync();
        Assert.Null(model.DraftStatusKey);
        Assert.False(renderer.Theme!.WallpaperBytes.IsEmpty);
        Assert.Null(renderer.Theme.Palette);
        Assert.Null(store.Saved);
    }

    [Fact]
    public async Task FailedVerificationKeepsThePreviousPreferenceAndSaveFailureKeepsTheLiveTheme()
    {
        var store = new PaletteStore { Saved = ThemePalette.Iris };
        var library = new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore());
        var blocked = new AppearanceViewModel(library, new ThemeApplicationService(new NotRenderedRenderer()),
            paletteStore: store) { SelectedPalette = ThemePalette.Ember };
        await blocked.StartSessionAsync(true);
        Assert.Equal("ThemeWallpaperNotRendered", blocked.SessionStatusKey);
        Assert.Same(ThemePalette.Iris, store.Saved);

        var renderer = new ReadyRenderer();
        store.Fail = true;
        var model = new AppearanceViewModel(library, new ThemeApplicationService(renderer),
            paletteStore: store) { SelectedPalette = ThemePalette.Ember };
        await model.StartSessionAsync(true);
        Assert.Equal("ThemePaletteSaveFailed", model.SessionStatusKey);
        Assert.Equal(ThemeApplicationState.Applied, model.SessionState);
        Assert.Same(ThemePalette.Ember, renderer.Theme!.Palette);
        Assert.Same(ThemePalette.Iris, store.Saved);
        store.Fail = false;
        await model.ApplyAsync();
        Assert.Same(ThemePalette.Ember, store.Saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisconnectDuringPaletteSaveKeepsRecoveryGuidance(bool failSave)
    {
        var renderer = new ReadyRenderer();
        var session = new ThemeApplicationService(renderer);
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preferences = new PaletteStore
        {
            Saved = ThemePalette.Iris,
            Fail = failSave,
            BeforeWrite = () =>
            {
                saving.SetResult();
                return release.Task;
            }
        };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            session, paletteStore: preferences) { SelectedPalette = ThemePalette.Ember };
        session.ConnectionLost += (_, _) => model.ReportConnectionLost();

        var enable = model.StartSessionAsync(true);
        await saving.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(model.CanCancel);
        renderer.Disconnect();
        release.SetResult();
        await enable;

        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, model.PortStatus);
        Assert.Equal(ThemeApplicationState.Failed, model.SessionState);
        Assert.Equal("ThemeConnectionLost", model.SessionStatusKey);
        Assert.Same(failSave ? ThemePalette.Iris : ThemePalette.Ember, preferences.Saved);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task OriginalWithFileBeforeFirstRefreshClearsPreviouslySavedPalette()
    {
        var store = new PaletteStore { Saved = ThemePalette.Iris };
        var renderer = new ReadyRenderer();
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            new ThemeApplicationService(renderer), paletteStore: store) { SelectedPalette = null };
        await using var image = new MemoryStream(Convert.FromBase64String(WallpaperPng));
        await model.ImportAsync(image, "Wallpaper", true, TestContext.Current.CancellationToken);
        await model.StartSessionAsync(true);
        Assert.NotNull(renderer.Theme);
        Assert.Null(renderer.Theme.Palette);
        Assert.Null(store.Saved);
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Null(model.SelectedPalette);
        Assert.False(model.HasDraft);
    }

    [Fact]
    public async Task PaletteLoadFailureDoesNotBlockTheLibraryAndRefreshCanRecover()
    {
        var store = new PaletteStore { Saved = ThemePalette.Tidepool, ReadFailure = true };
        var model = new AppearanceViewModel(new ThemeLibrary(new SafeThemeArchiveImporter(), new MemoryStore()),
            paletteStore: store);
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("ThemePaletteReadFailed", model.LibraryStatusKey);
        Assert.Null(model.SelectedPalette);
        store.ReadFailure = false;
        await model.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Same(ThemePalette.Tidepool, model.SelectedPalette);
        Assert.Equal("ThemeEmpty", model.LibraryStatusKey);
    }

    private sealed class PaletteStore : IThemePaletteStore
    {
        public ThemePalette? Saved { get; set; }
        public Func<Task>? BeforeWrite { get; init; }
        public bool Fail { get; set; }
        public bool ReadFailure { get; set; }
        public Task<ThemePalette?> ReadPaletteAsync(CancellationToken token) =>
            ReadFailure ? throw new IOException() : Task.FromResult(Saved);

        public async Task WritePaletteAsync(ThemePalette? palette, CancellationToken token)
        {
            if (BeforeWrite is not null)
                await BeforeWrite();
            if (Fail)
                throw new IOException();
            Saved = palette;
        }
    }

    private sealed class ReadyRenderer : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost;
        public CdpPortStatus PortStatus { get; private set; }
        public ValidatedTheme? Theme { get; private set; }
        public int Transparency { get; private set; }
        public int TintWrites { get; private set; }
        public bool RejectNextTint { get; set; }
        public int StartCalls { get; private set; }
        public bool BlockFirstStart { get; init; }
        public CdpCapability BlockedCapability { get; init; } = CdpCapability.AppMustExit;
        public CdpPortStatus BlockedPort { get; init; } = CdpPortStatus.Closed;
        public void ReportPendingRecovery() => PortStatus = CdpPortStatus.ClosureUnconfirmed;
        public void Disconnect()
        {
            ReportPendingRecovery();
            ConnectionLost?.Invoke(this, EventArgs.Empty);
        }

        public Task<RendererRestoreResult> ExitWithLockedRecordAsync()
        {
            Theme = null;
            PortStatus = CdpPortStatus.ClosureUnconfirmed;
            return Task.FromResult(new RendererRestoreResult(true, PortStatus) { RecordCleanupFailed = true });
        }

        public bool UsesWallpaperProfile { get; private set; }
        public int RestoreCalls { get; private set; }
        public Func<CancellationToken, Task>? BeforeCompletingTint { get; init; }
        public Queue<RendererRestoreResult>? RestoreResults { get; init; }
        public TaskCompletionSource? WaitBeforeRestore { get; init; }

        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            StartCalls++;
            UsesWallpaperProfile = useWallpaperProfile;
            if (BlockFirstStart && StartCalls == 1)
            {
                PortStatus = BlockedPort;
                return Task.FromResult(new RendererConnectionResult(BlockedCapability, PortStatus));
            }
            PortStatus = CdpPortStatus.Open;
            return Task.FromResult(new RendererConnectionResult(CdpCapability.Started, PortStatus));
        }

        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token)
        {
            Theme = theme;
            Transparency = transparency;
            return Task.FromResult(ThemeChangeResult.Completed);
        }

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token, ThemePalette? palette = null) =>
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

        public Action? BeforeLoad { get; set; }
        public ValidatedTheme? Theme { get; private set; }
        public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ThemeManifest>>(_themes.Values.Select(theme => theme.Manifest).ToArray());
        public Task<ValidatedTheme> LoadAsync(string id, CancellationToken token)
        {
            BeforeLoad?.Invoke();
            return Task.FromResult(_themes[id]);
        }
        public Task SaveAsync(ValidatedTheme theme, CancellationToken token)
        {
            Theme = theme;
            _themes[theme.Manifest.Id] = theme;
            return Task.CompletedTask;
        }
    }
}
