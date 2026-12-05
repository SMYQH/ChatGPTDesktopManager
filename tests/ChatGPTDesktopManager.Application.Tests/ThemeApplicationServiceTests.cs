using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class ThemeApplicationServiceTests
{
    [Fact]
    public async Task RefusedConsentDoesNotStartChatGpt()
    {
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);

        Assert.Equal(CdpCapability.ConsentRequired,
            await service.StartAsync(false, CancellationToken.None));
        Assert.Equal(0, renderer.Starts);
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
        await service.ApplyAsync(theme, CancellationToken.None);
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
        await service.ApplyAsync(previous, token);

        if (cancelAfterWrite)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            renderer.WaitAfterNextWrite = started;
            var applying = service.ApplyAsync(next, cancellation.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Same(next, renderer.Theme);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applying);
        }
        else
        {
            renderer.FailNextWrite = true;
            Assert.False(await service.ApplyAsync(next, token));
        }
        Assert.Same(previous, renderer.Theme);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
        Assert.Equal(CdpPortStatus.Open, service.PortStatus);
    }

    [Fact]
    public async Task LosingTheRendererDisablesApplicationUntilClosureIsVerified()
    {
        var token = TestContext.Current.CancellationToken;
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, token);
        var theme = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        Assert.True(await service.ApplyAsync(theme, token));
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ConnectionLost += (_, _) => changed.TrySetResult();

        renderer.LoseConnection();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(2), token);

        Assert.Equal(ThemeApplicationState.Failed, service.State);
        Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
        Assert.False(await service.ApplyAsync(theme, token));
        Assert.Equal(CdpCapability.AppMustExit, await service.StartAsync(true, token));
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
        public ValidatedTheme? Theme { get; private set; }
        public bool FailNextWrite { get; set; }
        public TaskCompletionSource? WaitAfterActivation { get; init; }
        public TaskCompletionSource? WaitAfterNextWrite { get; set; }
        public RendererConnectionResult StartResult { get; init; } = new(CdpCapability.Started, CdpPortStatus.Open);
        public RendererRestoreResult RestoreResult { get; set; } = new(true, CdpPortStatus.Closed);
        public CdpPortStatus PortStatus { get; private set; }

        public async Task<RendererConnectionResult> StartAsync(CancellationToken token)
        {
            Starts++;
            PortStatus = StartResult.PortStatus;
            if (WaitAfterActivation is { } waiting)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return StartResult;
        }

        public async Task<bool> SetThemeAsync(ValidatedTheme? theme, CancellationToken token)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                return false;
            }

            Theme = theme;
            if (WaitAfterNextWrite is { } waiting)
            {
                WaitAfterNextWrite = null;
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return true;
        }

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => Task.FromResult(RestoreResult);
    }
}
