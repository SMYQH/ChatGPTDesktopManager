using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public enum ThemeApplicationState { NoTheme, Unsupported, Applying, Applied, Paused, Restoring, Failed }

public sealed class ThemeApplicationService
{
    private readonly IChatGptRendererSession _renderer;
    private readonly SemaphoreSlim _operation = new(1);
    private ValidatedTheme? _applied;
    private ValidatedTheme? _paused;

    public ThemeApplicationService(IChatGptRendererSession renderer)
    {
        _renderer = renderer;
        _renderer.ConnectionLost += OnConnectionLost;
        PortStatus = renderer.PortStatus;
    }

    public event EventHandler? ConnectionLost;

    public ThemeApplicationState State { get; private set; }
    public CdpPortStatus PortStatus { get; private set; }

    public async Task<CdpCapability> StartAsync(bool consent, CancellationToken cancellationToken,
        bool useWallpaperProfile = false)
    {
        if (!consent)
            return CdpCapability.ConsentRequired;

        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (PortStatus == CdpPortStatus.Open && _renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            if (PortStatus != CdpPortStatus.Closed)
                return PortStatus == CdpPortStatus.Open ? CdpCapability.Started : CdpCapability.AppMustExit;

            var result = await _renderer.StartAsync(cancellationToken, useWallpaperProfile).ConfigureAwait(false);
            if (result.Capability == CdpCapability.Started && _renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return CdpCapability.RendererUnverified;
            }

            PortStatus = result.PortStatus;
            State = result.Capability == CdpCapability.Started ? ThemeApplicationState.NoTheme : ThemeApplicationState.Unsupported;
            return result.Capability;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            PortStatus = _renderer.PortStatus;
            State = PortStatus == CdpPortStatus.Closed ? ThemeApplicationState.NoTheme : ThemeApplicationState.Failed;
            throw;
        }
        finally
        {
            _operation.Release();
        }
    }

    public Task<ThemeChangeResult> ApplyAsync(ValidatedTheme theme, CancellationToken cancellationToken) =>
        ChangeAsync(theme, pause: false, resume: false, cancellationToken);

    public Task<ThemeChangeResult> PauseAsync(CancellationToken cancellationToken) =>
        ChangeAsync(null, pause: true, resume: false, cancellationToken);

    public Task<ThemeChangeResult> ResumeAsync(CancellationToken cancellationToken) =>
        ChangeAsync(null, pause: false, resume: true, cancellationToken);

    private async Task<ThemeChangeResult> ChangeAsync(ValidatedTheme? next, bool pause, bool resume, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (resume)
                next = _paused;
            if (PortStatus != CdpPortStatus.Open || (pause ? _applied is null : next is null))
                return ThemeChangeResult.Failed;
            if (_renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return ThemeChangeResult.Failed;
            }

            var previousState = State;
            var previousTheme = _applied;
            State = ThemeApplicationState.Applying;
            try
            {
                var result = await _renderer.SetThemeAsync(next, cancellationToken).ConfigureAwait(false);
                if (_renderer.PortStatus == CdpPortStatus.Open)
                {
                    if (result == ThemeChangeResult.WallpaperSurfaceUnavailable)
                    {
                        State = previousState;
                        return result;
                    }
                    if (result == ThemeChangeResult.Completed)
                    {
                        _applied = next;
                        _paused = pause ? previousTheme : null;
                        State = pause ? ThemeApplicationState.Paused : ThemeApplicationState.Applied;
                        return result;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A command may have been received before cancellation. Try to restore the previous value.
            }

            if (_renderer.PortStatus == CdpPortStatus.Open)
            {
                // Restoring a wallpaper repeats the transfer and renderer verification.
                using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                try
                {
                    var restored = await _renderer.SetThemeAsync(previousTheme, rollback.Token).ConfigureAwait(false);
                    State = restored == ThemeChangeResult.Completed ? previousState : ThemeApplicationState.Failed;
                }
                catch (OperationCanceledException) when (rollback.IsCancellationRequested)
                {
                    State = ThemeApplicationState.Failed;
                }
            }

            if (_renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            cancellationToken.ThrowIfCancellationRequested();
            return ThemeChangeResult.Failed;
        }
        finally
        {
            _operation.Release();
        }
    }

    private void OnConnectionLost(object? sender, EventArgs args) => _ = ObserveConnectionLossAsync();

    private async Task ObserveConnectionLossAsync()
    {
        await _operation.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PortStatus == CdpPortStatus.Closed || _renderer.PortStatus == CdpPortStatus.Open)
                return;

            MarkConnectionLost();
        }
        finally
        {
            _operation.Release();
        }
        ConnectionLost?.Invoke(this, EventArgs.Empty);
    }

    private void MarkConnectionLost()
    {
        _applied = null;
        _paused = null;
        PortStatus = CdpPortStatus.ClosureUnconfirmed;
        State = ThemeApplicationState.Failed;
    }

    public async Task<RendererRestoreResult> RestoreOfficialAsync(CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            State = ThemeApplicationState.Restoring;
            var result = await _renderer.RestoreAsync(cancellationToken).ConfigureAwait(false);
            PortStatus = result.PortStatus;
            if (result.AppearanceRestored)
            {
                _applied = null;
                _paused = null;
            }
            State = result.AppearanceRestored ? ThemeApplicationState.NoTheme : ThemeApplicationState.Failed;
            return result;
        }
        catch (OperationCanceledException)
        {
            PortStatus = _renderer.PortStatus;
            State = ThemeApplicationState.Failed;
            throw;
        }
        finally
        {
            _operation.Release();
        }
    }
}
