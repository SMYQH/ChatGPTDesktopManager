namespace ChatGPTDesktopManager.Application.Policy;

public sealed class ManagedUpdatePolicyService(
    IManagedPolicyCommands commands,
    Func<DateTimeOffset, CancellationToken, Task<bool>> hasRestarted,
    TimeProvider clock)
{
    private DateTimeOffset? _appliedAt;

    public UpdatePolicyStatus Status { get; private set; }
    public ManagedPolicyOutcome? LastOutcome { get; private set; }
    public bool? IsLocallyDisabled { get; private set; }

    public async Task<UpdatePolicyStatus> ReadAsync(CancellationToken cancellationToken)
    {
        if (await ReadLocalDisableAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Status is not (UpdatePolicyStatus.PendingRestart
                or UpdatePolicyStatus.EffectiveConfirmed or UpdatePolicyStatus.Overridden))
            {
                _appliedAt = await commands.GetLastWriteAsync(cancellationToken).ConfigureAwait(false);
                Status = _appliedAt is null ? UpdatePolicyStatus.LocalDisabled : UpdatePolicyStatus.PendingRestart;
            }
        }
        else
        {
            _appliedAt = null;
            Status = UpdatePolicyStatus.Unmanaged;
        }
        return Status;
    }

    public async Task<UpdatePolicyStatus> DisableAsync(CancellationToken cancellationToken)
    {
        LastOutcome = await commands.RunAsync(ManagedPolicyOperation.Disable, cancellationToken).ConfigureAwait(false);
        if (LastOutcome == ManagedPolicyOutcome.Changed)
        {
            IsLocallyDisabled = true;
            _appliedAt = clock.GetUtcNow();
            Status = UpdatePolicyStatus.PendingRestart;
            return Status;
        }
        if (LastOutcome is ManagedPolicyOutcome.Unchanged or ManagedPolicyOutcome.Cancelled)
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        await ReadLocalDisableAsync(cancellationToken).ConfigureAwait(false);
        return Status = UpdatePolicyStatus.Failed;
    }

    public async Task<UpdatePolicyStatus> RestoreAsync(CancellationToken cancellationToken)
    {
        LastOutcome = await commands.RunAsync(ManagedPolicyOperation.Restore, cancellationToken).ConfigureAwait(false);
        if (LastOutcome is ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged)
        {
            _appliedAt = null;
            Status = UpdatePolicyStatus.Unmanaged;
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        if (LastOutcome == ManagedPolicyOutcome.Cancelled)
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        await ReadLocalDisableAsync(cancellationToken).ConfigureAwait(false);
        return Status = UpdatePolicyStatus.Failed;
    }

    public async Task<UpdatePolicyStatus> ConfirmAsync(bool managedShown, CancellationToken cancellationToken)
    {
        if (!await ReadLocalDisableAsync(cancellationToken).ConfigureAwait(false))
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (_appliedAt is not { } appliedAt)
            return Status;
        if (!await hasRestarted(appliedAt, cancellationToken).ConfigureAwait(false))
            return Status = UpdatePolicyStatus.PendingRestart;

        return Status = managedShown ? UpdatePolicyStatus.EffectiveConfirmed : UpdatePolicyStatus.Overridden;
    }

    private async Task<bool> ReadLocalDisableAsync(CancellationToken cancellationToken)
    {
        IsLocallyDisabled = null;
        var disabled = await commands.GetLocalSettingAsync(cancellationToken).ConfigureAwait(false) == false;
        IsLocallyDisabled = disabled;
        return disabled;
    }
}
