using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public enum PackageOperationStatus
{
    Completed, AlreadyCurrent, NotInstalled, Busy, AccessDenied, PreservationUnavailable, InvalidPackage,
    Cancelled, Failed, InsufficientSpace
}

public interface IChatGptPackageInstaller
{
    // Check mayInstall after final verification, immediately before deployment. A refusal leaves the verified package cached.
    // Report a failed check as PackageVerificationException so the caller can present it.
    Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? mayInstall = null);

    Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken);
}

public interface IChatGptInstallation
{
    Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken);
}
