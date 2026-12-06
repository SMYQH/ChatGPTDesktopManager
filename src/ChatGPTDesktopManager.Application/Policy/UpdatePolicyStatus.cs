namespace ChatGPTDesktopManager.Application.Policy;

public enum UpdatePolicyStatus
{
    Unknown, Unmanaged, PendingRestart, EffectiveConfirmed, Overridden, Failed, RestoredPendingRestart
}
