using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class ChatGptWindowTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RestoringAProcessThatIsNotRunningReportsFailureInsteadOfThrowing()
    {
        Assert.False(ChatGptWindow.RestoreForeground(int.MaxValue, Token));
    }

    [Fact]
    public async Task AStalledNativeRestoreReportsFailureWhenTheSoftDeadlineExpires()
    {
        var worker = new StalledNativeRestore();
        try
        {
            var restoring = ChatGptWindow.TryRestoreAsync(worker.Restore, TimeSpan.FromSeconds(1), Token);
            var restored = await restoring.WaitAsync(TimeSpan.FromSeconds(10), Token);

            Assert.False(restored);
            Assert.True(worker.IsBlocked, "The soft deadline must expire while the native call is still running.");
        }
        finally
        {
            worker.Release();
        }

        await worker.Finished.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task CancellingTheCallerWhileTheNativeRestoreIsStalledPropagatesCancellation()
    {
        var worker = new StalledNativeRestore();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        try
        {
            var restoring = ChatGptWindow.TryRestoreAsync(worker.Restore, TimeSpan.FromMinutes(1), cancellation.Token);
            await worker.Entered.WaitAsync(TimeSpan.FromSeconds(10), Token);
            cancellation.Cancel();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => restoring.WaitAsync(TimeSpan.FromSeconds(10), Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.True(worker.IsBlocked, "Cancellation must reach the caller while the native call is still running.");
        }
        finally
        {
            worker.Release();
        }

        await worker.Finished.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    /// <summary>
    /// Stands in for a native restore call that has already started and cannot observe cancellation.
    /// </summary>
    private sealed class StalledNativeRestore
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public Task Finished => _finished.Task;

        public bool IsBlocked => _entered.Task.IsCompleted && !_finished.Task.IsCompleted;

        public bool Restore(CancellationToken cancellationToken)
        {
            _entered.TrySetResult();
            try
            {
                // The token is ignored on purpose: a native call that has started cannot be interrupted.
                _gate.Task.GetAwaiter().GetResult();
                return true;
            }
            finally
            {
                _finished.TrySetResult();
            }
        }

        public void Release() => _gate.TrySetResult();
    }
}
