using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public enum ThemeApplicationState { NoTheme, Unsupported, Applying, Applied, Paused, Restoring, Failed }

public sealed class ThemeApplicationService
{
    private readonly IChatGptRendererSession _renderer;
    private readonly SemaphoreSlim _operation = new(1);
    private ValidatedTheme? _applied;
    private int _appliedTransparency;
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
    public bool RecordCleanupFailed { get; private set; }

    public async Task<ChatGptCloseResult> CloseForEnableAsync(Func<Task<ChatGptCloseResult>> close)
    {
        await _operation.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PortStatus != CdpPortStatus.Closed)
                return ChatGptCloseResult.Unverified;

            // A recovery record may appear during confirmation or while the last process exits.
            if (_renderer.PortStatus == CdpPortStatus.Closed)
            {
                var result = await close().ConfigureAwait(false);
                if (_renderer.PortStatus == CdpPortStatus.Closed)
                    return result;
            }

            MarkConnectionLost();
            return ChatGptCloseResult.Unverified;
        }
        finally
        {
            _operation.Release();
        }
    }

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

    public Task<ThemeChangeResult> ApplyAsync(ValidatedTheme theme, int transparency, CancellationToken cancellationToken) =>
        ChangeAsync(theme, WallpaperTransparency.EnsureValid(transparency), pause: false, resume: false, cancellationToken);

    public Task<ThemeChangeResult> PauseAsync(CancellationToken cancellationToken) =>
        ChangeAsync(null, 0, pause: true, resume: false, cancellationToken);

    public Task<ThemeChangeResult> ResumeAsync(int transparency, CancellationToken cancellationToken) =>
        ChangeAsync(null, WallpaperTransparency.EnsureValid(transparency), pause: false, resume: true, cancellationToken);

    /// <summary>
    /// Changes only the transparency of the wallpaper that is already applied, so the image is not
    /// transferred and decoded again.
    /// </summary>
    public Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken cancellationToken)
    {
        WallpaperTransparency.EnsureValid(transparency);
        return ChangeTransparencyAsync(transparency, cancellationToken);
    }

    private async Task<ThemeChangeResult> ChangeAsync(ValidatedTheme? next, int transparency, bool pause, bool resume,
        CancellationToken cancellationToken)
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

            var tintNeedsRollback = false;
            if (next is not null && State == ThemeApplicationState.Applied && _paused is null
                && _applied is { } current && IsSameTheme(current, next)
                && (current.Manifest.Wallpaper is not null || current.Palette is null))
            {
                // Reuse the styles only if the wallpaper still paints on the current route.
                if (_appliedTransparency == transparency)
                {
                    if (current.Manifest.Wallpaper is null)
                        return ThemeChangeResult.Completed;

                    var verified = await _renderer.VerifyAppliedWallpaperAsync(transparency, cancellationToken, current.Palette)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_renderer.PortStatus != CdpPortStatus.Open)
                    {
                        MarkConnectionLost();
                        return ThemeChangeResult.Failed;
                    }
                    if (verified)
                        return ThemeChangeResult.Completed;
                }
                else if (current.Manifest.Wallpaper is not null)
                {
                    if (await TryTransparencyAsync(transparency, cancellationToken).ConfigureAwait(false) is { } quick)
                        return quick;
                    tintNeedsRollback = true;
                }
            }

            var previousState = State;
            var previousTheme = _applied;
            var previousTransparency = _appliedTransparency;
            var reason = ThemeChangeResult.Failed;
            State = ThemeApplicationState.Applying;
            try
            {
                reason = await _renderer.SetThemeAsync(next, transparency, cancellationToken).ConfigureAwait(false);
                if (_renderer.PortStatus == CdpPortStatus.Open)
                {
                    if (reason == ThemeChangeResult.WallpaperSurfaceUnavailable)
                    {
                        // The full write never reached the page, but the earlier tint command may have.
                        State = tintNeedsRollback
                            ? await RollbackTransparencyAsync(previousTransparency).ConfigureAwait(false)
                            : previousState;
                        if (_renderer.PortStatus != CdpPortStatus.Open)
                        {
                            MarkConnectionLost();
                            return ThemeChangeResult.Failed;
                        }
                        return reason;
                    }
                    if (reason == ThemeChangeResult.Completed)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _applied = next;
                        _appliedTransparency = transparency;
                        _paused = pause ? previousTheme : null;
                        State = pause ? ThemeApplicationState.Paused : ThemeApplicationState.Applied;
                        return reason;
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
                    var restored = await _renderer.SetThemeAsync(previousTheme, previousTransparency, rollback.Token)
                        .ConfigureAwait(false);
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
            return reason == ThemeChangeResult.WallpaperNotRendered && _renderer.PortStatus == CdpPortStatus.Open
                ? ThemeChangeResult.WallpaperNotRendered
                : ThemeChangeResult.Failed;
        }
        finally
        {
            _operation.Release();
        }
    }

    private async Task<ThemeChangeResult> ChangeTransparencyAsync(int transparency, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (PortStatus != CdpPortStatus.Open || State != ThemeApplicationState.Applied
                || _applied?.Manifest.Wallpaper is null)
                return ThemeChangeResult.Failed;
            if (_renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return ThemeChangeResult.Failed;
            }
            if (_appliedTransparency == transparency)
                return ThemeChangeResult.Completed;

            var previousTransparency = _appliedTransparency;
            var reason = ThemeChangeResult.Failed;
            State = ThemeApplicationState.Applying;
            try
            {
                reason = await _renderer.SetTransparencyAsync(transparency, cancellationToken).ConfigureAwait(false);
                if (reason == ThemeChangeResult.Completed && _renderer.PortStatus == CdpPortStatus.Open)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _appliedTransparency = transparency;
                    State = ThemeApplicationState.Applied;
                    return reason;
                }
                if (reason == ThemeChangeResult.WallpaperSurfaceUnavailable
                    && _renderer.PortStatus == CdpPortStatus.Open)
                {
                    State = ThemeApplicationState.Applied;
                    return reason;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A tint command may have been received before cancellation. Restore only the tint layer.
            }

            if (_renderer.PortStatus == CdpPortStatus.Open)
            {
                State = await RollbackTransparencyAsync(previousTransparency).ConfigureAwait(false);
            }

            if (_renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            cancellationToken.ThrowIfCancellationRequested();
            return reason == ThemeChangeResult.Completed ? ThemeChangeResult.Failed : reason;
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <summary>
    /// Writes only the transparency layer, then verifies wallpaper paint for an explicit Apply.
    /// Returns null when verification requires a full apply. Cancellation rolls back only the tint and propagates.
    /// </summary>
    private async Task<ThemeChangeResult?> TryTransparencyAsync(int transparency, CancellationToken cancellationToken)
    {
        var previousState = State;
        var previousTransparency = _appliedTransparency;
        State = ThemeApplicationState.Applying;
        try
        {
            var result = await _renderer.SetTransparencyAsync(transparency, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var verified = result == ThemeChangeResult.Completed && _renderer.PortStatus == CdpPortStatus.Open
                && await _renderer.VerifyAppliedWallpaperAsync(transparency, cancellationToken, _applied?.Palette).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_renderer.PortStatus != CdpPortStatus.Open)
            {
                MarkConnectionLost();
                return result == ThemeChangeResult.Completed ? ThemeChangeResult.Failed : result;
            }
            if (verified)
            {
                _appliedTransparency = transparency;
                State = previousState;
                return result;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_renderer.PortStatus == CdpPortStatus.Open)
                State = await RollbackTransparencyAsync(previousTransparency).ConfigureAwait(false);
            if (_renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            throw;
        }

        State = previousState;
        return null;
    }

    private async Task<ThemeApplicationState> RollbackTransparencyAsync(int transparency)
    {
        using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var restored = await _renderer.SetTransparencyAsync(transparency, rollback.Token).ConfigureAwait(false);
            return restored == ThemeChangeResult.Completed
                ? ThemeApplicationState.Applied
                : ThemeApplicationState.Failed;
        }
        catch (OperationCanceledException) when (rollback.IsCancellationRequested)
        {
            return ThemeApplicationState.Failed;
        }
    }

    private static bool IsSameTheme(ValidatedTheme applied, ValidatedTheme next) =>
        applied.Palette == next.Palette && applied.Manifest == next.Manifest &&
        applied.WallpaperBytes.Span.SequenceEqual(next.WallpaperBytes.Span);

    private void OnConnectionLost(object? sender, EventArgs args) => _ = ObserveConnectionLossAsync();

    private async Task ObserveConnectionLossAsync()
    {
        await _operation.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PortStatus == CdpPortStatus.Closed || RecordCleanupFailed || _renderer.PortStatus == CdpPortStatus.Open)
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
        ClearTrackedThemes();
        PortStatus = CdpPortStatus.ClosureUnconfirmed;
        State = ThemeApplicationState.Failed;
    }

    private void ClearTrackedThemes()
    {
        _applied = null;
        _paused = null;
        _appliedTransparency = 0;
    }

    public async Task<RendererRestoreResult> PrepareForExitAsync(Func<Task<RendererRestoreResult>> prepare)
    {
        await _operation.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = await prepare().ConfigureAwait(false);
            // A blocked exit leaves live styles intact. Verified exit disposes the connection
            // without a disconnect event, even when the recovery file cannot be removed.
            if (result.AppearanceRestored)
                AcceptRestoreResult(result);
            else
            {
                RecordCleanupFailed = false;
                if (_renderer.PortStatus == CdpPortStatus.ClosureUnconfirmed && PortStatus != CdpPortStatus.ClosureUnconfirmed)
                    MarkConnectionLost();
            }
            return result;
        }
        finally
        {
            _operation.Release();
        }
    }

    private void AcceptRestoreResult(RendererRestoreResult result)
    {
        PortStatus = result.PortStatus;
        RecordCleanupFailed = result.RecordCleanupFailed;
        // An unconfirmed restore may have cleared one sheet. Roll back any subsequent failed Apply to empty sheets.
        ClearTrackedThemes();
        State = result.AppearanceRestored ? ThemeApplicationState.NoTheme : ThemeApplicationState.Failed;
    }

    public async Task<RendererRestoreResult> RestoreOfficialAsync(CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        var previousState = State;
        try
        {
            State = ThemeApplicationState.Restoring;
            var result = await _renderer.RestoreAsync(cancellationToken).ConfigureAwait(false);
            AcceptRestoreResult(result);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (PortStatus == CdpPortStatus.Open && _renderer.PortStatus != CdpPortStatus.Open)
                MarkConnectionLost();
            else
                State = previousState;
            throw;
        }
        finally
        {
            _operation.Release();
        }
    }
}
