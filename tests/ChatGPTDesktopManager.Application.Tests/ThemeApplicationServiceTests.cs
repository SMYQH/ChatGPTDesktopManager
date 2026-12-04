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

    [Fact]
    public async Task FailedApplicationAttemptsToRestorePreviousTheme()
    {
        var renderer = new Renderer();
        var service = new ThemeApplicationService(renderer);
        await service.StartAsync(true, CancellationToken.None);
        var previous = new ValidatedTheme(new(1, "one", "One", "", null), ReadOnlyMemory<byte>.Empty);
        var next = new ValidatedTheme(new(1, "two", "Two", "", null), ReadOnlyMemory<byte>.Empty);
        await service.ApplyAsync(previous, CancellationToken.None);
        renderer.FailNextWrite = true;

        Assert.False(await service.ApplyAsync(next, CancellationToken.None));
        Assert.Same(previous, renderer.Theme);
        Assert.Equal(ThemeApplicationState.Applied, service.State);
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
        public RendererConnectionResult StartResult { get; init; } = new(CdpCapability.Started, CdpPortStatus.Open);
        public RendererRestoreResult RestoreResult { get; set; } = new(true, CdpPortStatus.Closed);
        public CdpPortStatus PortStatus { get; private set; }

        public Task<RendererConnectionResult> StartAsync(CancellationToken token)
        {
            Starts++;
            PortStatus = StartResult.PortStatus;
            return Task.FromResult(StartResult);
        }

        public Task<bool> SetThemeAsync(ValidatedTheme? theme, CancellationToken token)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                return Task.FromResult(false);
            }

            Theme = theme;
            return Task.FromResult(true);
        }

        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token) => Task.FromResult(RestoreResult);
    }
}
