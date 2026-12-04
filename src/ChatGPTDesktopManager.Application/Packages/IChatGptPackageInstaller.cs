using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public enum PackageOperationStatus
{
    Completed, AlreadyCurrent, NotInstalled, Busy, AccessDenied, PreservationUnavailable, InvalidPackage,
    Cancelled, Failed
}

public interface IChatGptPackageInstaller
{
    Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken);

    Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken);
}

public interface IChatGptInstallation
{
    Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken);
}
