using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public enum PackageOperationStatus
{
    Completed, AlreadyCurrent, NotInstalled, Busy, AccessDenied, PreservationUnavailable, InvalidPackage,
    Cancelled, Failed, InsufficientSpace, SourceChanged, RegistrationPending,
    PrerequisiteFailed, PolicyBlocked, DependencyFailed, ServiceDisabled,
    RegistrationFailed, DeploymentFailed, UntrustedCertificate
}

public interface IChatGptPackageInstaller
{
    // Verify the exact package before deployment. Keep it protected against writes and replacement until deployment completes.
    // Run checkDeployment after final verification. A returned status stops deployment and leaves the verified package cached.
    // Report a failed check as PackageVerificationException so the caller can present it.
    Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = null);

    Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken);
}

public interface IChatGptInstallation
{
    Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken);
}
