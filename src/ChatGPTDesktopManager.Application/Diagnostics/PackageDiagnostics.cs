using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Application.Diagnostics;

public static class PackageDiagnostics
{
    public static string DiagnosticOutcome(this ChatGptReleaseCheckFailure failure) => failure switch
    {
        ChatGptReleaseCheckFailure.None => "completed",
        ChatGptReleaseCheckFailure.SourceUnavailable => "source-unavailable",
        ChatGptReleaseCheckFailure.TimedOut => "timeout",
        ChatGptReleaseCheckFailure.InvalidMetadata => "invalid-metadata",
        _ => "failed"
    };

    public static string DiagnosticOutcome(this ChatGptInstallResult result) =>
        result.VerificationFailure is { } failure
            ? "verification-" + failure.ToString().ToLowerInvariant()
            : result.Status.DiagnosticOutcome();

    public static string DiagnosticOutcome(this PackageOperationStatus result) => result switch
    {
        PackageOperationStatus.Completed => "completed",
        PackageOperationStatus.AlreadyCurrent => "already-current",
        PackageOperationStatus.NotInstalled => "not-installed",
        PackageOperationStatus.RegistrationPending => "deferred",
        PackageOperationStatus.Cancelled => "cancelled",
        PackageOperationStatus.Busy => "busy",
        PackageOperationStatus.AccessDenied => "access-denied",
        PackageOperationStatus.PreservationUnavailable => "preservation-unavailable",
        PackageOperationStatus.InvalidPackage => "invalid-package",
        PackageOperationStatus.InsufficientSpace => "insufficient-space",
        PackageOperationStatus.SourceChanged => "source-changed",
        PackageOperationStatus.PrerequisiteFailed => "prerequisite-failed",
        PackageOperationStatus.PolicyBlocked => "policy-blocked",
        PackageOperationStatus.DependencyFailed => "dependency-failed",
        PackageOperationStatus.ServiceDisabled => "service-disabled",
        PackageOperationStatus.RegistrationFailed => "registration-failed",
        PackageOperationStatus.DeploymentFailed => "deployment-failed",
        PackageOperationStatus.UntrustedCertificate => "untrusted-certificate",
        _ => "failed"
    };
}
