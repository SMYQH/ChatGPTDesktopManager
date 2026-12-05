namespace ChatGPTDesktopManager.Application.Policy;

public enum ManagedPolicyOperation { Disable, Restore }

public enum ManagedPolicyOutcome
{
    Changed, Unchanged, NoBackup, Conflict, AccessDenied, Cancelled, InvalidDocument, Failed, InvalidBackup
}

public sealed record ManagedPolicyRevision(DateTimeOffset LastWrite, string Sha256);

public interface IManagedPolicyCommands
{
    Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken);
    Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken);
}
