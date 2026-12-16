using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class ThemeApplicationServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusedConsentDoesNotStartChatGpt(bool useWallpaperProfile)
    {
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);

        Assert.Equal(CdpCapability.ConsentRequired,
            await service.StartAsync(false, CancellationToken.None, useWallpaperProfile));
        Assert.Equal(0, renderer.Starts);
    }

    [Fact]
    public async Task ExplicitWallpaperProfileChoiceReachesTheRenderer()
    {
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);

        Assert.Equal(CdpCapability.Started, await service.StartAsync(true, TestContext.Current.CancellationToken,
            useWallpaperProfile: true));
        Assert.True(renderer.UsesWallpaperProfile);
    }

    [Fact]
    public async Task FailedLaunchKeepsClosureUnconfirmed()
    {
        var renderer = new Renderer { StartResult = new(CdpCapability.NoVerifiedListener, CdpPortStatus.ClosureUnconfirmed) };
        var service = new ThemeApplicationService(renderer);

        await service.StartAsync(true, CancellationToken.None);

        Assert.Equal(ThemeApplicationState.Unsupported, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
    }

    [Fact]
    public async Task CancelledStartKeepsRestorationRequiredAfterActivation()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer
        {
            StartResult = new(CdpCapability.NoVerifiedListener, CdpPortStatus.ClosureUnconfirmed),
            WaitAfterActivation = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var service = new ThemeApplicationService(renderer);
        var starting = service.StartAsync(true, cancellation.Token);
        await renderer.WaitAfterActivation.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);

        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.Equal(CdpCapability.AppMustExit, await service.StartAsync(true, token));
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task PauseLeavesPortOpenAndRestoreWaitsForProcessExit()
    {
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, CancellationToken.None);
        var theme = new ValidatedTheme(new(1, "one", "One", "body { color: #123; }", null),
            ReadOnlyMemory<byte>.Empty);
        await service.ApplyAsync(theme, WallpaperTransparency.Default, CancellationToken.None);
        await service.PauseAsync(CancellationToken.None);

        Assert.Equal(ThemeApplicationState.Paused, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Null(renderer.Theme);

        renderer.RestoreResult = new(true, CdpPortStatus.ClosureUnconfirmed);
        await service.RestoreOfficialAsync(CancellationToken.None);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);

        renderer.RestoreResult = new(true, CdpPortStatus.Closed);
        await service.RestoreOfficialAsync(CancellationToken.None);
        Assert.Equal(ThemeApplicationState.NoTheme, service.State);
        Assert.Equal(CdpPortStatus.Closed, service.PortStatus);
    }

    [Fact]
    public async Task LiveRestoreReusesTheStartedSessionForReapply()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer { RestoreResult = new(true, CdpPortStatus.Open) };
        var service = new ThemeApplicationService(renderer);
        var theme = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        Assert.Equal(CdpCapability.Started, await service.StartAsync(true, token));
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));

        var restored = await service.RestoreOfficialAsync(token);

        Assert.True(restored.AppearanceRestored);
        Assert.Equal(CdpPortStatus.Open, restored.PortStatus);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(ThemeApplicationState.NoTheme, service.State);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));
        Assert.Equal(1, renderer.Starts);
        Assert.Equal(2, renderer.Writes);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Fact]
    public async Task FailedApplyAfterUnconfirmedRestoreDoesNotReapplyOldWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer { RestoreResult = new(false, CdpPortStatus.Open) };
        var service = new ThemeApplicationService(renderer);
        var previous = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1 });
        var next = new ValidatedTheme(new(1, "two", "Two", "", "assets/two.png"), new byte[] { 2 });
        await service.StartAsync(true, token);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(previous, 30, token));

        var restored = await service.RestoreOfficialAsync(token);
        Assert.False(restored.AppearanceRestored);
        Assert.Equal(CdpPortStatus.Open, restored.PortStatus);
        renderer.NotRenderedNextWrite = true;
        Assert.Equal(ThemeChangeResult.WallpaperNotRendered, await service.ApplyAsync(next, 60, token));

        Assert.Null(renderer.Theme);
        Assert.Equal(1, renderer.Starts);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledRestoreKeepsTheLiveThemeState(bool paused)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var checkingProcesses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new Renderer { WaitBeforeRestore = checkingProcesses };
        var service = new ThemeApplicationService(renderer);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1 });
        await service.StartAsync(true, token);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 30, token));
        if (paused)
            Assert.Equal(ThemeChangeResult.Completed, await service.PauseAsync(token));

        var restoring = service.RestoreOfficialAsync(cancellation.Token);
        await checkingProcesses.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restoring);

        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(paused ? ThemeApplicationState.Paused : ThemeApplicationState.Applied, service.State);
        Assert.Same(paused ? null : theme, renderer.Theme);
        var changed = paused ? await service.ResumeAsync(60, token) : await service.SetTransparencyAsync(60, token);
        Assert.Equal(ThemeChangeResult.Completed, changed);
        Assert.Same(theme, renderer.Theme);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.Starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedApplicationRestoresPreviousTheme(bool cancelAfterWrite)
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var previous = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        var next = new ValidatedTheme(new(1, "two", "Two", "", null), ReadOnlyMemory<byte>.Empty);
        await service.ApplyAsync(previous, WallpaperTransparency.Default, token);

        if (cancelAfterWrite)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            renderer.WaitAfterNextWrite = started;
            var applying = service.ApplyAsync(next, WallpaperTransparency.Default, cancellation.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Same(next, renderer.Theme);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applying);
        }
        else
        {
            renderer.FailNextWrite = true;
            Assert.Equal(ThemeChangeResult.Failed, await service.ApplyAsync(next, WallpaperTransparency.Default, token));
        }
        Assert.Same(previous, renderer.Theme);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
    }

    [Fact]
    public async Task CancellationAfterCompletedThemeWriteRollsBackPreviousThemeAndTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var previous = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        var next = new ValidatedTheme(new(1, "two", "Two", "", null), ReadOnlyMemory<byte>.Empty);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(previous, 20, token));
        renderer.BeforeNextCompletedWrite = () => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ApplyAsync(next, 80, cancellation.Token));

        Assert.Same(previous, renderer.Theme);
        Assert.Equal(20, renderer.Transparency);
        Assert.Equal(3, renderer.Writes);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(CdpPortStatus.Open, renderer.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableWallpaperSurfaceDoesNotTriggerRollback(bool resume)
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var current = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1 });
        var next = new ValidatedTheme(new(1, "two", "Two", "", "assets/two.png"), new byte[] { 2 });
        await service.ApplyAsync(current, WallpaperTransparency.Default, token);
        if (resume)
            await service.PauseAsync(token);

        var state = service.State;
        var displayed = renderer.Theme;
        var writes = renderer.Writes;
        renderer.HasWallpaperSurface = false;

        Assert.Equal(ThemeChangeResult.WallpaperSurfaceUnavailable,
            await (resume ? service.ResumeAsync(WallpaperTransparency.Default, token)
                : service.ApplyAsync(next, WallpaperTransparency.Default, token)));
        Assert.Equal(writes + 1, renderer.Writes);
        Assert.Equal(state, service.State);
        Assert.Same(displayed, renderer.Theme);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);

        renderer.HasWallpaperSurface = true;
        Assert.Equal(ThemeChangeResult.Completed,
            await (resume ? service.ResumeAsync(WallpaperTransparency.Default, token)
                : service.ApplyAsync(next, WallpaperTransparency.Default, token)));
        Assert.Same(resume ? current : next, renderer.Theme);
    }

    [Fact]
    public async Task WallpaperThatDoesNotRenderRollsBackAndKeepsItsReason()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var previous = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        var next = new ValidatedTheme(new(1, "two", "Two", "", "assets/two.png"), new byte[] { 2 });
        await service.ApplyAsync(previous, WallpaperTransparency.Default, token);
        renderer.NotRenderedNextWrite = true;

        Assert.Equal(ThemeChangeResult.WallpaperNotRendered, await service.ApplyAsync(next, WallpaperTransparency.Default, token));
        Assert.Same(previous, renderer.Theme);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
    }

    [Fact]
    public async Task PaletteChangesVerifyTheCurrentRouteAndRollbackWithoutConfusingFileIds()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var original = new ValidatedTheme(new(1, "iris", "iris", "", "assets/image.png"), new byte[] { 4, 5 });
        var palette = original.WithPalette(ThemePalette.Iris);
        Assert.True(original.WallpaperBytes.Equals(palette.WallpaperBytes));

        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(original, 25, token));
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(palette, 25, token));
        Assert.Equal(2, renderer.Writes);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(palette, 42, token));
        Assert.Equal(2, renderer.Writes);
        Assert.Same(ThemePalette.Iris, Assert.Single(renderer.PaletteVerifications));
        renderer.NotRenderedNextWrite = true;
        Assert.Equal(ThemeChangeResult.WallpaperNotRendered,
            await service.ApplyAsync(original.WithPalette(ThemePalette.Ember), 50, token));
        Assert.Same(palette, renderer.Theme);
        Assert.Equal(42, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);

        var colors = ValidatedTheme.FromPalette(ThemePalette.Iris);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(colors, 50, token));
        Assert.Same(colors, renderer.Theme);
        Assert.Equal(ThemeChangeResult.Failed, await service.SetTransparencyAsync(21, token));
        Assert.Equal(ThemeChangeResult.Completed, await service.PauseAsync(token));
        Assert.Null(renderer.Theme);
        Assert.Equal(ThemeChangeResult.Completed, await service.ResumeAsync(50, token));
        Assert.Same(colors, renderer.Theme);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task ReapplyingTheSameThemeSkipsTheRendererTransfer()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));
        var writes = renderer.Writes;

        var same = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(same, WallpaperTransparency.Default, token));
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(WallpaperTransparency.Default, Assert.Single(renderer.WallpaperVerifications));

        var changed = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 4 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(changed, WallpaperTransparency.Default, token));
        Assert.Equal(writes + 1, renderer.Writes);

        // A paused session shows nothing, so the same theme must be transferred again.
        Assert.Equal(ThemeChangeResult.Completed, await service.PauseAsync(token));
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(same, WallpaperTransparency.Default, token));
        Assert.Equal(writes + 3, renderer.Writes);
    }

    [Fact]
    public async Task ReapplyingAnUnverifiedWallpaperRewritesTheStylesWithoutRelaunching()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer { VerifyWallpaperResult = false };
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 60, token));

        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 60, token));

        Assert.Equal(60, Assert.Single(renderer.WallpaperVerifications));
        Assert.Equal(2, renderer.Writes);
        Assert.Equal(0, renderer.TintWrites);
        Assert.Equal(1, renderer.Starts);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Fact]
    public async Task ChangingOnlyTheTransparencyRewritesTheSingleLayer()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;

        Assert.Equal(ThemeChangeResult.Completed, await service.SetTransparencyAsync(60, token));
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);

        // The same value changes nothing.
        Assert.Equal(ThemeChangeResult.Completed, await service.SetTransparencyAsync(60, token));
        Assert.Equal(1, renderer.TintWrites);

        // A refused layer is rolled back without transferring the wallpaper again.
        renderer.FailNextTint = true;
        renderer.ApplyBeforeTintFailure = true;
        Assert.Equal(ThemeChangeResult.Failed, await service.SetTransparencyAsync(45, token));
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(3, renderer.TintWrites);
        Assert.Empty(renderer.WallpaperVerifications);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task ReapplyingWithNewTransparencyReusesTheWallpaperOnlyIfItStillPaints(
        bool wallpaperVerified, int expectedWallpaperWrites)
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer { VerifyWallpaperResult = wallpaperVerified };
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 30, token));

        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 60, token));

        Assert.Equal(60, Assert.Single(renderer.WallpaperVerifications));
        Assert.Equal(expectedWallpaperWrites, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(1, renderer.Starts);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Fact]
    public async Task QueuedTransparencyUsesTheWallpaperAppliedBeforeItRuns()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var current = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1 });
        var next = new ValidatedTheme(new(1, "two", "Two", "", "assets/two.png"), new byte[] { 2 });
        await service.ApplyAsync(current, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        var portStatusRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continuePortStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.WaitForPortStatus = portStatusRequested;
        renderer.ContinuePortStatus = continuePortStatus;

        var checking = Task.Run(() => service.StartAsync(true, token));
        await portStatusRequested.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        var applying = service.ApplyAsync(next, WallpaperTransparency.Default, token);
        var changingTransparency = service.SetTransparencyAsync(60, token);
        continuePortStatus.TrySetResult();

        Assert.Equal(CdpCapability.Started, await checking);
        Assert.Equal(ThemeChangeResult.Completed, await applying);
        Assert.Equal(ThemeChangeResult.Completed, await changingTransparency);
        Assert.Same(next, renderer.Theme);
        Assert.Equal(writes + 1, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Fact]
    public async Task CancelledTransparencyRollsBackWithoutTransferringTheWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.WaitAfterNextTint = started;

        var changingTransparency = service.SetTransparencyAsync(60, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(60, renderer.Transparency);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => changingTransparency);

        Assert.Same(theme, renderer.Theme);
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(2, renderer.TintWrites);
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Fact]
    public async Task CancellationAfterCompletedTintWriteRollsBackOnlyTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, 20, token);
        var writes = renderer.Writes;
        renderer.BeforeNextCompletedTint = () => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SetTransparencyAsync(80, cancellation.Token));

        Assert.Same(theme, renderer.Theme);
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(2, renderer.TintWrites);
        Assert.Equal(20, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(CdpPortStatus.Open, renderer.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task CancelledSameThemeTintRollsBackWithoutTransferringTheWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.WaitAfterNextTint = started;

        var applying = service.ApplyAsync(theme, 60, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(60, renderer.Transparency);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applying);

        Assert.Same(theme, renderer.Theme);
        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(2, renderer.TintWrites);
        Assert.Equal(WallpaperTransparency.Default, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task CancelledSameThemeTintDoesNotRollbackOrTransferAfterDisconnect()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.WaitAfterNextTint = started;

        var applying = service.ApplyAsync(theme, 60, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        renderer.LoseConnection();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applying);

        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task SameThemeTintDoesNotReportSuccessAfterDisconnect()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        renderer.DisconnectOnTint = true;

        Assert.Equal(ThemeChangeResult.Failed, await service.ApplyAsync(theme, 60, token));

        Assert.Equal(writes, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task UnverifiedSameThemeTintRetriesTheFullTheme()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        await service.ApplyAsync(theme, WallpaperTransparency.Default, token);
        var writes = renderer.Writes;
        renderer.NotRenderedNextTint = true;

        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 60, token));

        Assert.Equal(writes + 1, renderer.Writes);
        Assert.Equal(1, renderer.TintWrites);
        Assert.Equal(60, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task UnrenderedSameThemeTintUnavailableFullRetryRestoresPreviousTintWithoutRelaunch()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", "assets/one.png"), new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 20, token));
        var writes = renderer.Writes;
        renderer.NotRenderedNextTint = true;
        renderer.HasWallpaperSurface = false;

        Assert.Equal(ThemeChangeResult.WallpaperSurfaceUnavailable,
            await service.ApplyAsync(theme, 60, token));

        Assert.Same(theme, renderer.Theme);
        Assert.Equal(writes + 1, renderer.Writes);
        Assert.Equal(2, renderer.TintWrites);
        Assert.Equal(20, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
        Assert.Equal(CdpPortStatus.Open, renderer.PortStatus);
        Assert.Equal(1, renderer.Starts);
    }

    [Fact]
    public async Task AFailedChangeRestoresThePreviousTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var previous = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        var next = new ValidatedTheme(new(1, "two", "Two", "", null), ReadOnlyMemory<byte>.Empty);
        await service.ApplyAsync(previous, 20, token);
        renderer.FailNextWrite = true;

        Assert.Equal(ThemeChangeResult.Failed, await service.ApplyAsync(next, 80, token));
        Assert.Same(previous, renderer.Theme);
        Assert.Equal(20, renderer.Transparency);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task TransparencyOutsideTheRangeIsRejected(int transparency)
    {
        var token = TestContext.Current.CancellationToken;
        var service = new ThemeApplicationService(new Renderer());
        var theme = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ApplyAsync(theme, transparency, token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ResumeAsync(transparency, token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SetTransparencyAsync(transparency, token));
    }

    [Fact]
    public async Task TransparencyNeedsAnAppliedWallpaper()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var cssOnly = new ValidatedTheme(new(1, "one", "One", "body { color: #123; }", null), ReadOnlyMemory<byte>.Empty);

        Assert.Equal(ThemeChangeResult.Failed, await service.SetTransparencyAsync(60, token));
        await service.ApplyAsync(cssOnly, WallpaperTransparency.Default, token);
        Assert.Equal(ThemeChangeResult.Failed, await service.SetTransparencyAsync(60, token));
        Assert.Equal(0, renderer.TintWrites);
    }

    [Fact]
    public async Task LosingTheRendererDisablesApplicationUntilClosureIsVerified()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ConnectionLost += (_, _) => changed.TrySetResult();

        renderer.LoseConnection();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.Equal(ThemeChangeResult.Failed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));
        Assert.Equal(CdpCapability.AppMustExit, await service.StartAsync(true, token));
    }

    [Fact]
    public async Task DisconnectBeforeStartReturnsDoesNotReportSuccess()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer { DisconnectOnStart = true };
        var service = new ThemeApplicationService(renderer);

        Assert.Equal(CdpCapability.RendererUnverified, await service.StartAsync(true, token));
        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.Equal(CdpCapability.AppMustExit, await service.StartAsync(true, token));
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("pause")]
    [InlineData("resume")]
    public async Task DisconnectBeforeThemeChangeReturnsDoesNotReportSuccessOrRetryTheWrite(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        var theme = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        await service.StartAsync(true, token);
        if (action is "pause" or "resume")
            Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, WallpaperTransparency.Default, token));
        if (action == "resume")
            Assert.Equal(ThemeChangeResult.Completed, await service.PauseAsync(token));
        var writes = renderer.Writes;
        renderer.DisconnectOnWrite = true;

        var result = await (action switch
        {
            "apply" => service.ApplyAsync(theme, WallpaperTransparency.Default, token),
            "pause" => service.PauseAsync(token),
            "resume" => service.ResumeAsync(WallpaperTransparency.Default, token),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });

        Assert.Equal(ThemeChangeResult.Failed, result);
        Assert.Equal(writes + 1, renderer.Writes);
        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
    }

    private sealed class Renderer : IChatGptRendererSession
    {
        public event EventHandler? ConnectionLost;

        public void LoseConnection()
        {
            PortStatus = CdpPortStatus.ClosureUnconfirmed;
            ConnectionLost?.Invoke(this, EventArgs.Empty);
        }

        public int Starts { get; private set; }
        public bool UsesWallpaperProfile { get; private set; }
        public int Writes { get; private set; }
        public int TintWrites { get; private set; }
        public int Transparency { get; private set; }
        public ValidatedTheme? Theme { get; private set; }
        public bool DisconnectOnStart { get; init; }
        public bool DisconnectOnWrite { get; set; }
        public bool FailNextWrite { get; set; }
        public bool FailNextTint { get; set; }
        public bool ApplyBeforeTintFailure { get; set; }
        public bool DisconnectOnTint { get; set; }
        public bool NotRenderedNextTint { get; set; }
        public bool NotRenderedNextWrite { get; set; }
        public bool HasWallpaperSurface { get; set; } = true;
        public bool VerifyWallpaperResult { get; init; } = true;
        public List<int> WallpaperVerifications { get; } = [];
        public List<ThemePalette?> PaletteVerifications { get; } = [];
        public TaskCompletionSource? WaitAfterActivation { get; init; }
        public TaskCompletionSource? WaitAfterNextWrite { get; set; }
        public TaskCompletionSource? WaitAfterNextTint { get; set; }
        public TaskCompletionSource? WaitBeforeRestore { get; init; }
        public Action? BeforeNextCompletedWrite
        {
            get => _beforeNextCompletedWrite;
            set => _beforeNextCompletedWrite = value;
        }
        public Action? BeforeNextCompletedTint
        {
            get => _beforeNextCompletedTint;
            set => _beforeNextCompletedTint = value;
        }
        public TaskCompletionSource? WaitForPortStatus { get; set; }
        public TaskCompletionSource? ContinuePortStatus { get; set; }
        public RendererConnectionResult StartResult { get; init; } = new(CdpCapability.Started, CdpPortStatus.Open);
        public RendererRestoreResult RestoreResult { get; set; } = new(true, CdpPortStatus.Closed);
        private Action? _beforeNextCompletedWrite;
        private Action? _beforeNextCompletedTint;
        private CdpPortStatus _portStatus;

        public CdpPortStatus PortStatus
        {
            get
            {
                if (WaitForPortStatus is { } waiting)
                {
                    WaitForPortStatus = null;
                    waiting.TrySetResult();
                    ContinuePortStatus?.Task.GetAwaiter().GetResult();
                }

                return _portStatus;
            }
            private set => _portStatus = value;
        }

        public async Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            Starts++;
            UsesWallpaperProfile = useWallpaperProfile;
            PortStatus = StartResult.PortStatus;
            if (WaitAfterActivation is { } waiting)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (DisconnectOnStart)
                LoseConnection();
            return StartResult;
        }

        public async Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token)
        {
            Writes++;
            Transparency = transparency;
            if (!HasWallpaperSurface && theme?.Manifest.Wallpaper is not null)
                return ThemeChangeResult.WallpaperSurfaceUnavailable;
            if (FailNextWrite)
            {
                FailNextWrite = false;
                return ThemeChangeResult.Failed;
            }
            if (NotRenderedNextWrite)
            {
                NotRenderedNextWrite = false;
                Theme = theme;
                return ThemeChangeResult.WallpaperNotRendered;
            }

            Theme = theme;
            if (WaitAfterNextWrite is { } waiting)
            {
                WaitAfterNextWrite = null;
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (DisconnectOnWrite)
                LoseConnection();
            Interlocked.Exchange(ref _beforeNextCompletedWrite, null)?.Invoke();
            return ThemeChangeResult.Completed;
        }

        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token, ThemePalette? palette = null)
        {
            WallpaperVerifications.Add(transparency);
            PaletteVerifications.Add(palette);
            return Task.FromResult(VerifyWallpaperResult);
        }

        public async Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token)
        {
            TintWrites++;
            if (NotRenderedNextTint)
            {
                NotRenderedNextTint = false;
                Transparency = transparency;
                return ThemeChangeResult.WallpaperNotRendered;
            }
            if (FailNextTint)
            {
                FailNextTint = false;
                if (ApplyBeforeTintFailure)
                    Transparency = transparency;
                return ThemeChangeResult.Failed;
            }

            Transparency = transparency;
            if (WaitAfterNextTint is { } waiting)
            {
                WaitAfterNextTint = null;
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (DisconnectOnTint)
                LoseConnection();

            Interlocked.Exchange(ref _beforeNextCompletedTint, null)?.Invoke();
            return ThemeChangeResult.Completed;
        }

        public async Task<RendererRestoreResult> RestoreAsync(CancellationToken token)
        {
            if (WaitBeforeRestore is { } waiting)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            PortStatus = RestoreResult.PortStatus;
            return RestoreResult;
        }
    }
}
