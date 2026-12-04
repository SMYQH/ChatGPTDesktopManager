namespace ChatGPTDesktopManager.Application.Policy;

public enum UpdatePolicyStatus
{
    Unknown, Unmanaged, LocalDisabled, PendingRestart, EffectiveConfirmed, Overridden, Failed
}
