namespace ChatGPTDesktopManager.Application.Policy;

public sealed class ManagedUpdatePolicyService(
    IManagedPolicyCommands commands,
    Func<DateTimeOffset, CancellationToken, Task<bool>> hasRestarted,
    TimeProvider clock)
{
    private ManagedPolicyRevision? _revision;
    private DateTimeOffset _restartRequiredAfter;
    private DateTimeOffset _lastPolicyReadAt;
    private DateTimeOffset? _restoredAt;

    public UpdatePolicyStatus Status { get; private set; }
    public ManagedPolicyOutcome? LastOutcome { get; private set; }
    public bool? IsLocallyDisabled { get; private set; }

    public async Task<UpdatePolicyStatus> ReadAsync(CancellationToken cancellationToken)
    {
        await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (_restoredAt is { } restoredAt && await hasRestarted(restoredAt, cancellationToken).ConfigureAwait(false))
        {
            _restoredAt = null;
            // The local policy may have changed during the process check.
            await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        }
        return Status;
    }

    private async Task ReadLocalPolicyAsync(CancellationToken cancellationToken)
    {
        var revision = await ReadLocalDisableRevisionAsync(cancellationToken).ConfigureAwait(false);
        var previousReadAt = _lastPolicyReadAt;
        _lastPolicyReadAt = clock.GetUtcNow();
        if (revision is null)
        {
            _revision = null;
            Status = _restoredAt is null ? UpdatePolicyStatus.Unmanaged : UpdatePolicyStatus.RestoredPendingRestart;
            return;
        }

        _restoredAt = null;
        if (revision != _revision)
        {
            // Editors can preserve timestamps. Require a restart after detection if they do.
            _restartRequiredAfter = revision.LastWrite <= previousReadAt
                ? _lastPolicyReadAt
                : revision.LastWrite;
            _revision = revision;
            Status = UpdatePolicyStatus.PendingRestart;
        }
        else if (Status == UpdatePolicyStatus.Failed)
            Status = UpdatePolicyStatus.PendingRestart;
    }

    public Task<UpdatePolicyStatus> DisableAsync(CancellationToken cancellationToken) =>
        RunAsync(ManagedPolicyOperation.Disable, cancellationToken);

    public Task<UpdatePolicyStatus> RestoreAsync(CancellationToken cancellationToken) =>
        RunAsync(ManagedPolicyOperation.Restore, cancellationToken);

    public async Task<UpdatePolicyStatus> ConfirmAsync(bool managedShown, CancellationToken cancellationToken)
    {
        var presentedRevision = _revision;
        await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (presentedRevision is null || presentedRevision != _revision)
            return Status;
        if (!await hasRestarted(_restartRequiredAfter, cancellationToken).ConfigureAwait(false))
            return Status = UpdatePolicyStatus.PendingRestart;

        await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (presentedRevision != _revision)
            return Status;

        return Status = managedShown ? UpdatePolicyStatus.EffectiveConfirmed : UpdatePolicyStatus.Overridden;
    }

    private async Task<UpdatePolicyStatus> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken)
    {
        LastOutcome = await commands.RunAsync(operation, cancellationToken).ConfigureAwait(false);
        if (operation == ManagedPolicyOperation.Restore && LastOutcome == ManagedPolicyOutcome.Changed)
            _restoredAt = clock.GetUtcNow();
        await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (LastOutcome is not (ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged or ManagedPolicyOutcome.Cancelled))
            Status = UpdatePolicyStatus.Failed;
        return Status;
    }

    private async Task<ManagedPolicyRevision?> ReadLocalDisableRevisionAsync(CancellationToken cancellationToken)
    {
        IsLocallyDisabled = null;
        try
        {
            var revision = await commands.GetLocalDisableRevisionAsync(cancellationToken).ConfigureAwait(false);
            IsLocallyDisabled = revision is not null;
            return revision;
        }
        catch
        {
            _revision = null;
            Status = UpdatePolicyStatus.Unknown;
            throw;
        }
    }
}
