using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsChatGptPackageInstaller(IPackageVerifier verifier,
    Func<string, PackageRelease, CancellationToken, Task<PackageOperationStatus>>? requestElevation = null) :
    IChatGptPackageInstaller, IChatGptInstallation
{
    private const int ElevationRequired = unchecked((int)0x800702E4);
    private readonly SemaphoreSlim _deployment = new(1, 1);

    public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
        Task.Run(() => FindInstalled(new PackageManager()) is { } package ? GetVersion(package) : null,
            cancellationToken);

    public Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = null) => RunAsync(async (manager, token) =>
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
        if (checkDeployment is not null && await checkDeployment(token).ConfigureAwait(false) is { } blocked)
            return blocked;
        token.ThrowIfCancellationRequested();

        var packageUri = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = "", Path = path }.Uri;
        var status = await DeployAsync(async deploymentToken =>
        {
            var result = await manager.AddPackageAsync(packageUri, null, DeploymentOptions.None).AsTask(deploymentToken)
                .ConfigureAwait(false);
            return result.ExtendedErrorCode?.HResult ?? 0;
        }, requestElevation is null ? null : retryToken => requestElevation(path, release, retryToken),
            token).ConfigureAwait(false);
        if (status is not (PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent))
            return status;

        var installedVersion = FindInstalled(manager) is { } current ? GetVersion(current) : null;
        if (installedVersion is null || installedVersion < release.Version)
            return PackageOperationStatus.Failed;
        return installedVersion > release.Version ? PackageOperationStatus.AlreadyCurrent : status;
    }, cancellationToken);

    internal static async Task<PackageOperationStatus> DeployAsync(Func<CancellationToken, Task<int>> deploy,
        Func<CancellationToken, Task<PackageOperationStatus>>? elevate, CancellationToken cancellationToken)
    {
        int result;
        try
        {
            result = await deploy(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error.HResult == ElevationRequired)
        {
            result = ElevationRequired;
        }

        if (result != ElevationRequired || elevate is null)
            return ConvertDeploymentError(result);

        cancellationToken.ThrowIfCancellationRequested();
        return await elevate(cancellationToken).ConfigureAwait(false);
    }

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
        unchecked((int)0x80070005) or ElevationRequired => PackageOperationStatus.AccessDenied,
        unchecked((int)0x800704C7) or unchecked((int)0x80073CF8) => PackageOperationStatus.Cancelled,
        unchecked((int)0x80073D02) => PackageOperationStatus.Busy,
        _ when WindowsPackageDiskSpace.IsDiskFull(code) => PackageOperationStatus.InsufficientSpace,
        _ => PackageOperationStatus.Failed
    };
}
