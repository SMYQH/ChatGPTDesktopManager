namespace ChatGPTDesktopManager.Application.Policy;

public enum ManagedPolicyOperation { Disable, Restore }

public enum ManagedPolicyOutcome
{
    Changed, Unchanged, NoBackup, Conflict, AccessDenied, Cancelled, InvalidDocument, Failed
}

public interface IManagedPolicyCommands
{
    Task<bool?> GetLocalSettingAsync(CancellationToken cancellationToken);
    Task<DateTimeOffset?> GetLastWriteAsync(CancellationToken cancellationToken) =>
        Task.FromResult<DateTimeOffset?>(null);
    Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken);
}
