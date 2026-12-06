using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Policy;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class ManagedUpdatePolicyViewModelTests
{
    [Fact]
    public async Task SwitchReflectsThePolicyAfterChangesCancellationAndConflicts()
    {
        var commands = new PolicyCommands();
        var model = new ManagedUpdatePolicyViewModel(new ManagedUpdatePolicyService(
            commands, (_, _) => Task.FromResult(false), TimeProvider.System));

        Assert.Null(model.IsLocallyDisabled);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsLocallyDisabled);
        Assert.False(model.RestoreCommand.CanExecute(null));

        commands.Outcome = ManagedPolicyOutcome.Cancelled;
        await model.DisableCommand.ExecuteAsync(null);
        Assert.False(model.IsLocallyDisabled);
        Assert.Equal("PolicyOutcomeCancelled", model.StatusKey);

        commands.Outcome = ManagedPolicyOutcome.Changed;
        await model.DisableCommand.ExecuteAsync(null);
        Assert.True(model.IsLocallyDisabled);
        Assert.Equal("PolicyPendingRestart", model.StatusKey);
        Assert.False(model.DisableCommand.CanExecute(null));

        commands.Outcome = ManagedPolicyOutcome.Conflict;
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.True(model.IsLocallyDisabled);
        Assert.Equal("PolicyOutcomeConflict", model.StatusKey);

        commands.Outcome = ManagedPolicyOutcome.Changed;
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.False(model.IsLocallyDisabled);
        Assert.Equal("PolicyRestoredPendingRestart", model.StatusKey);
        Assert.False(model.ConfirmManagedCommand.CanExecute(true));

        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("PolicyRestoredPendingRestart", model.StatusKey);
    }

    private sealed class PolicyCommands : IManagedPolicyCommands
    {
        private ManagedPolicyRevision? _revision;
        public ManagedPolicyOutcome Outcome { get; set; }

        public Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_revision);

        public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken)
        {
            if (Outcome == ManagedPolicyOutcome.Changed)
                _revision = operation == ManagedPolicyOperation.Disable
                    ? new ManagedPolicyRevision(DateTimeOffset.UtcNow, "disabled") : null;
            return Task.FromResult(Outcome);
        }
    }
}
