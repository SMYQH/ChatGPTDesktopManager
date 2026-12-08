namespace ChatGPTDesktopManager.Application.Policy;

public enum UpdatePolicyStatus
{
    Unknown, Unmanaged, PendingRestart, LocallyDisabled, Failed, RestoredPendingRestart
}
