using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsChatGptPackageInstaller(IPackageVerifier verifier) :
    IChatGptPackageInstaller, IChatGptInstallation
{
    private readonly SemaphoreSlim _deployment = new(1, 1);

    public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
        Task.Run(() => FindInstalled(new PackageManager()) is { } package ? GetVersion(package) : null,
            cancellationToken);

    public Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? mayInstall = null) => RunAsync(async (manager, token) =>
    {
        if (FindInstalled(manager) is { } installed && GetVersion(installed) >= release.Version)
            return PackageOperationStatus.AlreadyCurrent;

        var path = Path.GetFullPath(verifiedPackagePath);
        if (!Path.GetExtension(path).Equals(".msix", StringComparison.OrdinalIgnoreCase))
            return PackageOperationStatus.InvalidPackage;

        // Keep the same package available without granting another process permission to write or replace it.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = await verifier.VerifyAsync(path, release, token).ConfigureAwait(false);
        if (!result.IsValid)
            throw new PackageVerificationException(result.Failure);
        if (!WindowsPackageDiskSpace.Current.CanDeploy(release.Size))
            return PackageOperationStatus.InsufficientSpace;
        if (mayInstall is not null && !await mayInstall(token).ConfigureAwait(false))
            return PackageOperationStatus.Busy;
        token.ThrowIfCancellationRequested();

        var packageUri = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = "", Path = path }.Uri;
        var deployment = await manager.AddPackageAsync(packageUri, null, DeploymentOptions.None).AsTask(token)
            .ConfigureAwait(false);
        var code = ConvertDeploymentError(deployment.ExtendedErrorCode?.HResult ?? 0);
        if (code != PackageOperationStatus.Completed)
            return code;

        return FindInstalled(manager) is { } current && GetVersion(current) == release.Version
            ? PackageOperationStatus.Completed : PackageOperationStatus.Failed;
    }, cancellationToken);

    public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
        RunAsync(async (manager, token) =>
        {
            var installed = FindInstalled(manager);
            if (installed is null)
                return PackageOperationStatus.NotInstalled;

            // Windows only honors PreserveApplicationData for packages registered in development mode.
            if (!removeAppData && !installed.IsDevelopmentMode)
                return PackageOperationStatus.PreservationUnavailable;

            var options = removeAppData ? RemovalOptions.None : RemovalOptions.PreserveApplicationData;
            token.ThrowIfCancellationRequested();
            var result = await manager.RemovePackageAsync(installed.Id.FullName, options).AsTask(token).ConfigureAwait(false);
            var code = ConvertDeploymentError(result.ExtendedErrorCode?.HResult ?? 0);
            return code == PackageOperationStatus.Completed && FindInstalled(manager) is not null
                ? PackageOperationStatus.Failed : code;
        }, cancellationToken);

    private async Task<PackageOperationStatus> RunAsync(
        Func<PackageManager, CancellationToken, Task<PackageOperationStatus>> operation, CancellationToken cancellationToken)
    {
        if (!await _deployment.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return PackageOperationStatus.Busy;

        try
        {
            return await Task.Run(() => operation(new PackageManager(), cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return PackageOperationStatus.Cancelled;
        }
        catch (Exception exception) when (exception is (IOException or COMException or UnauthorizedAccessException)
            and not PackageVerificationException)
        {
            return ConvertDeploymentError(exception.HResult);
        }
        finally
        {
            _deployment.Release();
        }
    }

    private static Package? FindInstalled(PackageManager manager) =>
        manager.FindPackagesForUser("", PackageRelease.OfficialFamily)
            .Where(package => package.Id.Name == PackageRelease.OfficialIdentity
                && string.Equals(package.Id.Publisher, PackageRelease.OfficialPublisher, StringComparison.OrdinalIgnoreCase)
                && !package.IsResourcePackage && !package.IsFramework)
            .OrderByDescending(GetVersion)
            .FirstOrDefault();

    private static Version GetVersion(Package package)
    {
        var v = package.Id.Version;
        return new Version(v.Major, v.Minor, v.Build, v.Revision);
    }

    private static PackageOperationStatus ConvertDeploymentError(int code) => code switch
    {
        0 => PackageOperationStatus.Completed,
        unchecked((int)0x80070005) or unchecked((int)0x800702E4) => PackageOperationStatus.AccessDenied,
        unchecked((int)0x800704C7) or unchecked((int)0x80073CF8) => PackageOperationStatus.Cancelled,
        unchecked((int)0x80073D02) => PackageOperationStatus.Busy,
        _ when WindowsPackageDiskSpace.IsDiskFull(code) => PackageOperationStatus.InsufficientSpace,
        _ => PackageOperationStatus.Failed
    };
}
