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

    public async Task<CdpCapability> StartAsync(bool consent, CancellationToken cancellationToken)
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

            var result = await _renderer.StartAsync(cancellationToken).ConfigureAwait(false);
            if (result.Capability == CdpCapability.Started && _renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return CdpCapability.NoVerifiedListener;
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

    public Task<bool> ApplyAsync(ValidatedTheme theme, CancellationToken cancellationToken) =>
        ChangeAsync(theme, pause: false, resume: false, cancellationToken);

    public Task<bool> PauseAsync(CancellationToken cancellationToken) =>
        ChangeAsync(null, pause: true, resume: false, cancellationToken);

    public Task<bool> ResumeAsync(CancellationToken cancellationToken) =>
        ChangeAsync(null, pause: false, resume: true, cancellationToken);

    private async Task<bool> ChangeAsync(ValidatedTheme? next, bool pause, bool resume, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (resume)
                next = _paused;
            if (PortStatus != CdpPortStatus.Open || (pause ? _applied is null : next is null))
                return false;
            if (_renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return false;
            }

            var previousState = State;
            var previousTheme = _applied;
            State = ThemeApplicationState.Applying;
            try
            {
                if (await _renderer.SetThemeAsync(next, cancellationToken).ConfigureAwait(false)
                    && _renderer.PortStatus == CdpPortStatus.Open)
                {
                    _applied = next;
                    _paused = pause ? previousTheme : null;
                    State = pause ? ThemeApplicationState.Paused : ThemeApplicationState.Applied;
                    return true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A command may have been received before cancellation. Try to restore the previous value.
            }

            if (_renderer.PortStatus == CdpPortStatus.Open)
            {
                using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    State = await _renderer.SetThemeAsync(previousTheme, rollback.Token).ConfigureAwait(false)
                        ? previousState : ThemeApplicationState.Failed;
                }
                catch (OperationCanceledException) when (rollback.IsCancellationRequested)
                {
                    State = ThemeApplicationState.Failed;
                }
            }

            if (_renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            cancellationToken.ThrowIfCancellationRequested();
            return false;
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
