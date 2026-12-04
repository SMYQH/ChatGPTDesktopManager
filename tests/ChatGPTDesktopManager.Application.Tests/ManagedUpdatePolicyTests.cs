using ChatGPTDesktopManager.Application.Policy;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class ManagedUpdatePolicyTests
{
    [Fact]
    public async Task Requires_a_restart_and_the_user_observing_managed_state()
    {
        var time = TimeProvider.System;
        var commands = new Commands();
        var hasRestarted = false;
        var service = new ManagedUpdatePolicyService(commands,
            (_, _) => Task.FromResult(hasRestarted), time);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.DisableAsync(token));
        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ConfirmAsync(true, token));
        hasRestarted = true;
        Assert.Equal(UpdatePolicyStatus.Overridden, await service.ConfirmAsync(false, token));
        Assert.Equal(UpdatePolicyStatus.EffectiveConfirmed, await service.ConfirmAsync(true, token));
        Assert.Equal(UpdatePolicyStatus.Unmanaged, await service.RestoreAsync(token));
    }

    [Fact]
    public async Task ReadsTheLocalPolicyTimestampAfterManagerRestart()
    {
        var commands = new Commands();
        var token = TestContext.Current.CancellationToken;
        await commands.RunAsync(ManagedPolicyOperation.Disable, token);
        var service = new ManagedUpdatePolicyService(commands, (_, _) => Task.FromResult(true), TimeProvider.System);

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));
        Assert.Equal(UpdatePolicyStatus.EffectiveConfirmed, await service.ConfirmAsync(true, token));
    }

    private sealed class Commands : IManagedPolicyCommands
    {
        private bool? _enabled;
        private DateTimeOffset? _lastWrite;

        public Task<bool?> GetLocalSettingAsync(CancellationToken cancellationToken) => Task.FromResult(_enabled);

        public Task<DateTimeOffset?> GetLastWriteAsync(CancellationToken cancellationToken) => Task.FromResult(_lastWrite);

        public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken)
        {
            _enabled = operation == ManagedPolicyOperation.Disable ? false : null;
            _lastWrite = DateTimeOffset.UtcNow;
            return Task.FromResult(ManagedPolicyOutcome.Changed);
        }
    }
}
