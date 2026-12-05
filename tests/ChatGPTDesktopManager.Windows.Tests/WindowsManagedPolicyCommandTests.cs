using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Policy;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsManagedPolicyCommandTests : IDisposable
{
    private const string OriginalPolicy = "# Existing settings\r\n[features]\r\nunrelated = true\r\n";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string PolicyPath => Path.Combine(_directory.FullName, "requirements.toml");
    private string JournalPath => Path.Combine(_directory.FullName, "update-policy-backup.json");

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{}")]
    public async Task DisablingDoesNotOverwriteAnUnreadableBackup(string backup)
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(PolicyPath, OriginalPolicy, token);
        await File.WriteAllTextAsync(JournalPath, backup, token);

        var result = await RunAsync(ManagedPolicyOperation.Disable, new AtomicPolicyFileWriter(PolicyPath));

        Assert.Equal(ManagedPolicyOutcome.InvalidBackup, result);
        Assert.Equal(OriginalPolicy, await File.ReadAllTextAsync(PolicyPath, token));
        Assert.Equal(backup, await File.ReadAllTextAsync(JournalPath, token));
    }

    [Fact]
    public async Task RestoreDoesNotTrustAnOriginalChecksumThatDisagreesWithSavedBytes()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(PolicyPath, OriginalPolicy, token);
        var writer = new AtomicPolicyFileWriter(PolicyPath);
        var originalHash = AtomicPolicyFileWriter.Hash(await writer.ReadAsync(token))!;
        Assert.Equal(ManagedPolicyOutcome.Changed, await RunAsync(ManagedPolicyOperation.Disable, writer));
        var applied = await writer.ReadAsync(token);
        var journal = await File.ReadAllTextAsync(JournalPath, token);
        var damaged = journal.Replace(originalHash, AtomicPolicyFileWriter.Hash(applied)!, StringComparison.Ordinal);
        Assert.NotEqual(journal, damaged);
        await File.WriteAllTextAsync(JournalPath, damaged, token);

        var result = await RunAsync(ManagedPolicyOperation.Restore, writer);

        Assert.Equal(ManagedPolicyOutcome.InvalidBackup, result);
        Assert.Equal(applied, await writer.ReadAsync(token));
        Assert.Equal(damaged, await File.ReadAllTextAsync(JournalPath, token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"FileExisted\":false,\"FileExisted\":false,")]
    public async Task RestoreRequiresOneExplicitFileExistenceValue(string fileExistedProperties)
    {
        var token = TestContext.Current.CancellationToken;
        var writer = new AtomicPolicyFileWriter(PolicyPath);
        Assert.Equal(ManagedPolicyOutcome.Changed, await RunAsync(ManagedPolicyOperation.Disable, writer));
        var applied = await writer.ReadAsync(token);
        var journal = await File.ReadAllTextAsync(JournalPath, token);
        var damaged = journal.Replace("\"FileExisted\":false,", fileExistedProperties, StringComparison.Ordinal);
        Assert.NotEqual(journal, damaged);
        await File.WriteAllTextAsync(JournalPath, damaged, token);

        var result = await RunAsync(ManagedPolicyOperation.Restore, writer);

        Assert.Equal(ManagedPolicyOutcome.InvalidBackup, result);
        Assert.Equal(applied, await writer.ReadAsync(token));
        Assert.Equal(damaged, await File.ReadAllTextAsync(JournalPath, token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_retry_after_failure_before_the_policy_write_preserves_the_original(bool existed)
    {
        var token = TestContext.Current.CancellationToken;
        if (existed)
            await File.WriteAllTextAsync(PolicyPath, OriginalPolicy, token);

        var writer = new AtomicPolicyFileWriter(PolicyPath);
        var original = await writer.ReadAsync(token);
        await LeavePreparedJournalAsync(writer);
        Assert.Equal(original, await writer.ReadAsync(token));
        Assert.Empty(_directory.EnumerateFiles("*.tmp"));

        Assert.Equal(ManagedPolicyOutcome.Changed, await RunAsync(ManagedPolicyOperation.Disable, writer));
        Assert.Contains("in_app_updates = false", await File.ReadAllTextAsync(PolicyPath, token));
        Assert.Equal(ManagedPolicyOutcome.Changed, await RunAsync(ManagedPolicyOperation.Restore, writer));
        Assert.Equal(original, await writer.ReadAsync(token));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public async Task A_retry_preserves_the_journal_if_another_editor_changes_the_prepared_policy()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(PolicyPath, OriginalPolicy, token);
        var writer = new AtomicPolicyFileWriter(PolicyPath);
        await LeavePreparedJournalAsync(writer);
        var originalJournal = await File.ReadAllBytesAsync(JournalPath, token);
        var externalPolicy = OriginalPolicy.Replace("true", "false", StringComparison.Ordinal);
        var reads = 0;
        var editingWriter = new FixtureWriter(async readToken =>
        {
            var contents = await writer.ReadAsync(readToken);
            if (reads++ == 0)
                await File.WriteAllTextAsync(PolicyPath, externalPolicy, readToken);
            return contents;
        }, writer.ReplaceAsync);

        await Assert.ThrowsAsync<PolicyConflictException>(() => RunAsync(ManagedPolicyOperation.Disable, editingWriter));

        Assert.Equal(externalPolicy, await File.ReadAllTextAsync(PolicyPath, token));
        Assert.Equal(originalJournal, await File.ReadAllBytesAsync(JournalPath, token));
        Assert.Equal(ManagedPolicyOutcome.Conflict, await RunAsync(ManagedPolicyOperation.Disable, writer));
        await Assert.ThrowsAsync<PolicyConflictException>(() => RunAsync(ManagedPolicyOperation.Restore, writer));
    }

    [Fact]
    public async Task A_retry_after_failure_following_restore_completes_journal_cleanup()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(PolicyPath, OriginalPolicy, token);
        var writer = new AtomicPolicyFileWriter(PolicyPath);
        Assert.Equal(ManagedPolicyOutcome.Changed, await RunAsync(ManagedPolicyOperation.Disable, writer));
        var interrupted = new FixtureWriter(writer.ReadAsync, async (hash, contents, writeToken) =>
        {
            await writer.ReplaceAsync(hash, contents, writeToken);
            throw new IOException("Simulated interruption after the file was restored.");
        });

        await Assert.ThrowsAsync<IOException>(() => RunAsync(ManagedPolicyOperation.Restore, interrupted));
        Assert.Equal(OriginalPolicy, await File.ReadAllTextAsync(PolicyPath, token));
        Assert.True(File.Exists(JournalPath));

        Assert.Equal(ManagedPolicyOutcome.Unchanged, await RunAsync(ManagedPolicyOperation.Restore, writer));
        Assert.Equal(OriginalPolicy, await File.ReadAllTextAsync(PolicyPath, token));
        Assert.False(File.Exists(JournalPath));
    }

    private async Task LeavePreparedJournalAsync(AtomicPolicyFileWriter writer)
    {
        var diskFull = new FixtureWriter(writer.ReadAsync, (_, _, _) =>
            Task.FromException(new IOException("Simulated disk full.", unchecked((int)0x80070070))));
        var error = await Assert.ThrowsAsync<IOException>(() => RunAsync(ManagedPolicyOperation.Disable, diskFull));
        Assert.Equal(unchecked((int)0x80070070), error.HResult);
        Assert.True(File.Exists(JournalPath));
    }

    private Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, IPrivilegedFileWriter writer) =>
        WindowsManagedPolicyCommand.RunJournaledAsync(operation, writer, JournalPath);

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class FixtureWriter(Func<CancellationToken, Task<byte[]?>> read,
        Func<string?, byte[]?, CancellationToken, Task> replace) : IPrivilegedFileWriter
    {
        public Task<byte[]?> ReadAsync(CancellationToken cancellationToken) => read(cancellationToken);

        public Task ReplaceAsync(string? expectedHash, byte[]? replacement, CancellationToken cancellationToken) =>
            replace(expectedHash, replacement, cancellationToken);
    }
}
