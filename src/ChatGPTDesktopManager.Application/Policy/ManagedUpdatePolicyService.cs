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
        var revision = _revision;
        var restartAfter = Status == UpdatePolicyStatus.PendingRestart ? _restartRequiredAfter : _restoredAt;
        if (restartAfter is not { } cutoff || !await hasRestarted(cutoff, cancellationToken).ConfigureAwait(false))
            return Status;

        _restoredAt = null;
        // The local policy may have changed during the process check.
        await ReadLocalPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (revision is not null && revision == _revision)
            Status = UpdatePolicyStatus.LocallyDisabled;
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
