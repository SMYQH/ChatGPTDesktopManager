using System.Security.Principal;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Core.Policy;

namespace ChatGPTDesktopManager.Windows.Policy;

public static class WindowsManagedPolicyCommand
{
    internal static string OpenAiDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenAI");
    internal static string PolicyDirectory => Path.Combine(OpenAiDirectory, "Codex");
    internal static string PolicyPath => Path.Combine(PolicyDirectory, "requirements.toml");

    public static Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken) =>
        GetLocalDisableRevisionAsync(PolicyPath, cancellationToken);

    internal static async Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(string path,
        CancellationToken cancellationToken)
    {
        var writer = new AtomicPolicyFileWriter(path);
        var (contents, lastWrite) = await writer.ReadVersionAsync(cancellationToken).ConfigureAwait(false);
        if (contents is null || new RequirementsTomlEditor().GetInAppUpdates(ManagedUpdatePolicyStore.Decode(contents)) != false)
            return null;

        return new ManagedPolicyRevision(lastWrite, AtomicPolicyFileWriter.Hash(contents)!);
    }

    public static async Task<ManagedPolicyOutcome> ExecuteElevatedAsync(ManagedPolicyOperation operation)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return ManagedPolicyOutcome.AccessDenied;

            PolicyDirectorySecurity.EnsureDirectory(OpenAiDirectory, userRead: true);
            PolicyDirectorySecurity.EnsureDirectory(PolicyDirectory, userRead: true);
            PolicyDirectorySecurity.VerifyFile(PolicyPath, userRead: true);
            var journalDirectory = Path.Combine(PolicyDirectory, ".chatgpt-desktop-manager");
            PolicyDirectorySecurity.EnsureDirectory(journalDirectory, userRead: false);
            var journalPath = Path.Combine(journalDirectory, "update-policy-backup.json");
            PolicyDirectorySecurity.VerifyFile(journalPath, userRead: false);

            await using var journalLock = new FileStream(Path.Combine(journalDirectory, "update-policy.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var writer = new AtomicPolicyFileWriter(PolicyPath);
            var editor = new RequirementsTomlEditor();
            var store = new ManagedUpdatePolicyStore(editor, writer);
            var previous = await ReadJournalAsync(journalPath).ConfigureAwait(false);
            var currentHash = AtomicPolicyFileWriter.Hash(await writer.ReadAsync(default).ConfigureAwait(false));

            if (operation == ManagedPolicyOperation.Restore)
            {
                if (previous is null)
                    return ManagedPolicyOutcome.NoBackup;
                if (currentHash != previous.OriginalSha256)
                    await store.RestoreAsync(previous, default).ConfigureAwait(false);
                File.Delete(journalPath);
                return currentHash == previous.OriginalSha256
                    ? ManagedPolicyOutcome.Unchanged : ManagedPolicyOutcome.Changed;
            }

            if (operation != ManagedPolicyOperation.Disable)
                return ManagedPolicyOutcome.Failed;

            if (previous is not null && currentHash == previous.AppliedSha256)
                return ManagedPolicyOutcome.Unchanged;
            if (previous is not null && currentHash != previous.OriginalSha256)
                return ManagedPolicyOutcome.Conflict;
            var snapshot = await store.SetInAppUpdatesAsync(false,
                entry => WriteJournalAsync(journalPath, entry), default).ConfigureAwait(false);
            return snapshot.OriginalSha256 == snapshot.AppliedSha256
                ? ManagedPolicyOutcome.Unchanged : ManagedPolicyOutcome.Changed;
        }
        catch (PolicyConflictException) { return ManagedPolicyOutcome.Conflict; }
        catch (UnauthorizedAccessException) { return ManagedPolicyOutcome.AccessDenied; }
        catch (InvalidDataException) { return ManagedPolicyOutcome.InvalidDocument; }
        catch (JsonException) { return ManagedPolicyOutcome.Failed; }
        catch (IOException) { return ManagedPolicyOutcome.Failed; }
    }

    private static async Task<PolicySnapshot?> ReadJournalAsync(string path)
    {
        if (!File.Exists(path))
            return null;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, useAsync: true);
        if (stream.Length > 2 * AtomicPolicyFileWriter.MaximumBytes)
            throw new InvalidDataException("The policy backup exceeds its size limit.");
        return await JsonSerializer.DeserializeAsync<PolicySnapshot>(stream).ConfigureAwait(false);
    }

    private static async Task WriteJournalAsync(string path, PolicySnapshot snapshot)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
