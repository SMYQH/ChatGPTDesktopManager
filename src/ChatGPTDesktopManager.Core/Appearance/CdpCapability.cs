namespace ChatGPTDesktopManager.Core.Appearance;

public enum CdpCapability
{
    ConsentRequired,
    AppMustExit,
    Started,
    NoVerifiedListener,
    UnsupportedDefaultProfile,
    AccessDenied,
    Unknown,
    DreamSkinActive,
    DreamSkinStateUnverified,
    OfficialAppUnavailable,
    AppActivationFailed,
    ProcessUnverified,
    RendererUnverified,
    DebugLaunchDenied
}

public enum CdpPortStatus { Closed, Open, ClosureUnconfirmed }

public sealed record RendererConnectionResult(CdpCapability Capability, CdpPortStatus PortStatus);

public sealed record RendererRestoreResult(bool AppearanceRestored, CdpPortStatus PortStatus)
{
    public bool RecordCleanupFailed { get; init; }
    public bool RestartFailed { get; init; }
}
