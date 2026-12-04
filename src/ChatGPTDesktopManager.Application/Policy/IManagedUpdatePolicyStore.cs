using ChatGPTDesktopManager.Core.Policy;

namespace ChatGPTDesktopManager.Application.Policy;

public interface IManagedUpdatePolicyStore
{
    Task<bool?> GetInAppUpdatesAsync(CancellationToken cancellationToken);
    Task<PolicySnapshot> SetInAppUpdatesAsync(bool? value, CancellationToken cancellationToken);
    Task RestoreAsync(PolicySnapshot snapshot, CancellationToken cancellationToken);
}

public sealed class PolicyConflictException() : IOException("The policy changed since it was read.");
