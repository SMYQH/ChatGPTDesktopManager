using ChatGPTDesktopManager.Application.Policy;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class ManagedUpdatePolicyTests
{
    [Fact]
    public async Task ReadingLocalPolicyClearsTheRestartNoticeAfterRestart()
    {
        var time = TimeProvider.System;
        var commands = new Commands();
        var hasRestarted = false;
        var service = new ManagedUpdatePolicyService(commands,
            (_, _) => Task.FromResult(hasRestarted), time);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.DisableAsync(token));
        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));
        hasRestarted = true;
        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
        Assert.True(service.IsLocallyDisabled);
        Assert.Equal(UpdatePolicyStatus.RestoredPendingRestart, await service.RestoreAsync(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoredPolicyRequiresARestartAfterTheRestore(bool disableDuringRestartCheck)
    {
        var originalWrite = DateTimeOffset.UnixEpoch;
        var restoredAt = originalWrite.AddMinutes(2);
        var clock = new TestClock(restoredAt);
        var lastStart = restoredAt;
        var commands = new Commands { Revision = new(originalWrite, "disabled") };
        var service = new ManagedUpdatePolicyService(commands, (cutoff, _) =>
        {
            if (cutoff == originalWrite)
                return Task.FromResult(false);
            Assert.Equal(restoredAt, cutoff);
            if (lastStart <= cutoff)
                return Task.FromResult(false);
            if (disableDuringRestartCheck)
                commands.Revision = new(clock.UtcNow, "external");
            return Task.FromResult(true);
        }, clock);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));
        Assert.Equal(UpdatePolicyStatus.RestoredPendingRestart, await service.RestoreAsync(token));
        Assert.False(service.IsLocallyDisabled);
        Assert.Equal(UpdatePolicyStatus.RestoredPendingRestart, await service.ReadAsync(token));

        lastStart = restoredAt.AddSeconds(1);
        clock.UtcNow = lastStart.AddSeconds(1);
        Assert.Equal(disableDuringRestartCheck ? UpdatePolicyStatus.PendingRestart : UpdatePolicyStatus.Unmanaged,
            await service.ReadAsync(token));
        Assert.Equal(disableDuringRestartCheck, service.IsLocallyDisabled);
    }

    [Fact]
    public async Task ReadsTheLocalPolicyTimestampAfterManagerRestart()
    {
        var commands = new Commands();
        var token = TestContext.Current.CancellationToken;
        await commands.RunAsync(ManagedPolicyOperation.Disable, token);
        var write = commands.Revision!.LastWrite;
        var service = new ManagedUpdatePolicyService(commands,
            (cutoff, _) => Task.FromResult(cutoff == write), TimeProvider.System);

        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
    }

    [Fact]
    public async Task DisablingPolicyRewrittenExternallyRequiresAnotherRestart()
    {
        var initialWrite = DateTimeOffset.UnixEpoch;
        var externalWrite = initialWrite.AddMinutes(2);
        var lastStart = initialWrite.AddMinutes(1);
        var commands = new Commands { Revision = new(initialWrite, "initial") };
        var clock = new TestClock(lastStart.AddSeconds(1));
        var service = new ManagedUpdatePolicyService(commands,
            (cutoff, _) => Task.FromResult(lastStart > cutoff), clock);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));

        commands.Revision = new(externalWrite, "external");
        clock.UtcNow = externalWrite.AddSeconds(1);
        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));
        Assert.True(service.IsLocallyDisabled);

        lastStart = externalWrite.AddMinutes(1);
        clock.UtcNow = lastStart.AddSeconds(1);
        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
    }

    [Fact]
    public async Task ChangedContentsWithPreservedTimestampRequireRestartAfterDetection()
    {
        var initialWrite = DateTimeOffset.UnixEpoch;
        var detected = initialWrite.AddMinutes(2);
        var lastStart = initialWrite.AddMinutes(1);
        var commands = new Commands { Revision = new(initialWrite, "initial") };
        var service = new ManagedUpdatePolicyService(commands,
            (cutoff, _) => Task.FromResult(lastStart > cutoff), new TestClock(detected));
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
        commands.Revision = new(initialWrite, "external");

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));

        lastStart = detected.AddSeconds(1);
        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackdatedPolicyRequiresRestartAfterDetection(bool previouslyDisabled)
    {
        var originalWrite = DateTimeOffset.UnixEpoch;
        var processStarted = originalWrite.AddMinutes(2);
        var clock = new TestClock(originalWrite.AddMinutes(3));
        var commands = new Commands { Revision = previouslyDisabled ? new(originalWrite, "original") : null };
        var service = new ManagedUpdatePolicyService(commands,
            (cutoff, _) => Task.FromResult(processStarted > cutoff), clock);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(previouslyDisabled ? UpdatePolicyStatus.LocallyDisabled : UpdatePolicyStatus.Unmanaged,
            await service.ReadAsync(token));
        commands.Revision = new(originalWrite.AddMinutes(1), "restored");
        clock.UtcNow = originalWrite.AddMinutes(4);

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));

        processStarted = clock.UtcNow.AddSeconds(1);
        clock.UtcNow = processStarted.AddSeconds(1);
        Assert.Equal(UpdatePolicyStatus.LocallyDisabled, await service.ReadAsync(token));
    }

    [Fact]
    public async Task KeepsRestartNoticeWhenPolicyChangesDuringProcessCheck()
    {
        var initialWrite = DateTimeOffset.UnixEpoch;
        var commands = new Commands { Revision = new(initialWrite, "initial") };
        var service = new ManagedUpdatePolicyService(commands, (_, _) =>
        {
            commands.Revision = new(initialWrite.AddMinutes(2), "external");
            return Task.FromResult(true);
        }, TimeProvider.System);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(UpdatePolicyStatus.PendingRestart, await service.ReadAsync(token));
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Commands : IManagedPolicyCommands
    {
        internal ManagedPolicyRevision? Revision { get; set; }

        public Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Revision);

        public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken)
        {
            Revision = operation == ManagedPolicyOperation.Disable
                ? new ManagedPolicyRevision(DateTimeOffset.UtcNow, "disabled") : null;
            return Task.FromResult(ManagedPolicyOutcome.Changed);
        }
    }
}
