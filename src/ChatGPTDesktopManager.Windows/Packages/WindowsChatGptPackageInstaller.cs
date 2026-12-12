using System.Diagnostics;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsChatGptPackageInstaller(IPackageVerifier verifier,
    Func<string, PackageRelease, CancellationToken, Task<PackageOperationStatus>>? requestElevation = null,
    IDiagnosticLog? diagnostics = null, Func<CancellationToken, Task<bool>>? confirmClose = null) :
    IChatGptPackageInstaller, IChatGptInstallation
{
    private const int ElevationRequired = unchecked((int)0x800702E4);
    private const int PackagedServiceRequiresAdmin = unchecked((int)0x80073D28);
    private const int PackageDowngrade = unchecked((int)0x80073D06);
    private readonly SemaphoreSlim _deployment = new(1, 1);

    public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
        Task.Run(() => FindInstalled(new PackageManager()) is { } package ? GetVersion(package) : null,
            cancellationToken);

    public Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = null) =>
        RunAsync("deploy", async (manager, token) =>
    {
        Version? ReadRegistered() => FindInstalled(manager) is { } current ? GetVersion(current) : null;
        var installed = ReadRegistered();
        if (installed >= release.Version)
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
        token.ThrowIfCancellationRequested();

        var packageUri = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = "", Path = path }.Uri;
        return await DeployVerifiedAsync(installed, release.Version, checkDeployment,
            async (options, deploymentToken) =>
            {
                var deployment = options.DeferRegistrationWhenPackagesAreInUse || options.ForceTargetAppShutdown
                    ? manager.AddPackageByUriAsync(packageUri, options)
                    : manager.AddPackageAsync(packageUri, null, DeploymentOptions.None);
                var result = await deployment.AsTask(deploymentToken).ConfigureAwait(false);
                return (result.ExtendedErrorCode?.HResult ?? 0, result.IsRegistered);
            }, ReadRegistered, requestElevation is null ? null :
                retryToken => RequestElevationAsync(path, release, requestElevation, retryToken), token).ConfigureAwait(false);
    }, cancellationToken);

    internal static async Task<PackageOperationStatus> RequestElevationAsync(string path, PackageRelease release,
        Func<string, PackageRelease, CancellationToken, Task<PackageOperationStatus>> elevate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = $"ChatGPT-{PackageRelease.GetArchitectureLabel(release.Architecture)}-{release.Version}.msix";
        if (string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
            return await elevate(path, release, token).ConfigureAwait(false);

        // Keep the elevated helper's filename checks and its independent verification of the package.
        var directory = Directory.CreateTempSubdirectory("ChatGPTDesktopManager-");
        var staged = Path.Combine(directory.FullName, name);
        var created = false;
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true);
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                created = true;
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            using var hold = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
            token.ThrowIfCancellationRequested();
            return await elevate(staged, release, token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (created)
                    File.Delete(staged);
                directory.Delete();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An open handle can delay cleanup. Never delete other files in the staging directory.
            }
        }
    }

    internal async Task<PackageOperationStatus> DeployVerifiedAsync(Version? before, Version target,
        Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment,
        Func<AddPackageOptions, CancellationToken, Task<(int Error, bool IsRegistered)>> add,
        Func<Version?> readRegistered, Func<CancellationToken, Task<PackageOperationStatus>>? elevate,
        CancellationToken token)
    {
        if (before is not null)
            await diagnostics.RecordAsync("install", "deploy-version-before", packageVersion: before).ConfigureAwait(false);
        await diagnostics.RecordAsync("install", "deploy-version-target", packageVersion: target).ConfigureAwait(false);

        // Interactive updates can stage while ChatGPT is in use. Scheduled updates require it to be closed.
        if (checkDeployment is not null && await checkDeployment(token).ConfigureAwait(false) is { } blocked)
            return blocked;
        var canDefer = checkDeployment is null && before is not null;
        var status = await AttemptAsync(new AddPackageOptions { DeferRegistrationWhenPackagesAreInUse = canDefer },
            checkDeployment is null ? elevate : null).ConfigureAwait(false);
        if (!canDefer || confirmClose is null
            || status is not (PackageOperationStatus.RegistrationPending or PackageOperationStatus.Busy))
            return status;

        token.ThrowIfCancellationRequested();
        var approved = await confirmClose(token).ConfigureAwait(false);
        await diagnostics.RecordAsync("install", approved ? "deploy-close-approved" : "deploy-close-declined").ConfigureAwait(false);
        if (!approved)
            return status;

        token.ThrowIfCancellationRequested();
        var current = readRegistered();
        if (current is null)
            return PackageOperationStatus.NotInstalled;
        if (current >= target)
            return PackageOperationStatus.AlreadyCurrent;
        if (current != before)
            return PackageOperationStatus.Busy;

        return await AttemptAsync(new AddPackageOptions { ForceTargetAppShutdown = true }, null).ConfigureAwait(false);

        async Task<PackageOperationStatus> AttemptAsync(AddPackageOptions options,
            Func<CancellationToken, Task<PackageOperationStatus>>? requestElevation)
        {
            token.ThrowIfCancellationRequested();
            var elapsed = Stopwatch.StartNew();
            var reportedPending = false;
            var newerPackageReported = false;
            var result = await DeployAsync(async deploymentToken =>
            {
                var (error, registered) = await add(options, deploymentToken).ConfigureAwait(false);
                if (error == 0)
                {
                    reportedPending = !registered;
                    await diagnostics.RecordElapsedAsync("install",
                        registered ? "deploy-native-registered" : "deploy-native-unregistered", elapsed).ConfigureAwait(false);
                }
                return error;
            }, requestElevation, token, code =>
            {
                newerPackageReported = code == PackageDowngrade;
                return RecordNativeErrorAsync("deploy", code);
            }).ConfigureAwait(false);
            if (newerPackageReported)
                result = PackageOperationStatus.AlreadyCurrent;
            if (result is not (PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent))
                return result;

            var after = readRegistered();
            if (after is not null)
                await diagnostics.RecordAsync("install", "deploy-version-after", packageVersion: after).ConfigureAwait(false);
            // Build 19044 can return IsRegistered=true for a deferred update while the old package still owns registration.
            var pending = result == PackageOperationStatus.Completed && options.DeferRegistrationWhenPackagesAreInUse
                && (reportedPending || after == before);
            var outcome = ConfirmRegistration(result, pending, after, target);
            if (outcome is PackageOperationStatus.RegistrationPending or PackageOperationStatus.Failed)
                await diagnostics.RecordAsync("install", outcome == PackageOperationStatus.RegistrationPending
                    ? "deploy-registration-pending" : "deploy-registration-mismatch").ConfigureAwait(false);
            return outcome;
        }
    }

    internal static PackageOperationStatus ConfirmRegistration(PackageOperationStatus status, bool registrationPending,
        Version? installed, Version requested) => installed switch
    {
        _ when installed > requested => PackageOperationStatus.AlreadyCurrent,
        _ when installed == requested => status,
        _ when registrationPending => PackageOperationStatus.RegistrationPending,
        _ => PackageOperationStatus.Failed
    };

    internal static async Task<PackageOperationStatus> DeployAsync(Func<CancellationToken, Task<int>> deploy,
        Func<CancellationToken, Task<PackageOperationStatus>>? elevate, CancellationToken cancellationToken,
        Func<int, Task>? recordFailure = null)
    {
        int result;
        try
        {
            result = await deploy(cancellationToken).ConfigureAwait(false);
        }
        // WinRT can project a deployment HRESULT as a managed exception other than COMException.
        catch (Exception error) when (error is COMException or UnauthorizedAccessException
            || (uint)error.HResult >> 16 == 0x8007)
        {
            result = error.HResult;
        }

        if (result < 0 && recordFailure is not null)
            await recordFailure(result).ConfigureAwait(false);
        if (result is not (ElevationRequired or PackagedServiceRequiresAdmin) || elevate is null)
            return ConvertDeploymentError(result);

        cancellationToken.ThrowIfCancellationRequested();
        return await elevate(cancellationToken).ConfigureAwait(false);
    }

    public Task<PackageOperationStatus> ReinstallAsync(CancellationToken cancellationToken) =>
        RunAsync("reinstall", async (manager, token) =>
        {
            var installed = FindInstalled(manager);
            if (installed is null)
                return PackageOperationStatus.NotInstalled;
            if (installed.IsDevelopmentMode)
                return PackageOperationStatus.InvalidPackage;
            if (!(await ChatGptProcesses.ReadAsync(token).ConfigureAwait(false)).HasExited)
                return PackageOperationStatus.Busy;

            var fullName = installed.Id.FullName;
            token.ThrowIfCancellationRequested();
            var status = await DeployAsync(async deploymentToken =>
            {
                var result = await manager.RegisterPackageByFullNameAsync(fullName, [], DeploymentOptions.None)
                    .AsTask(deploymentToken).ConfigureAwait(false);
                return result.ExtendedErrorCode?.HResult ?? 0;
            }, null, token, code => RecordNativeErrorAsync("reinstall", code)).ConfigureAwait(false);
            return status == PackageOperationStatus.Completed && FindInstalled(manager)?.Id.FullName != fullName
                ? PackageOperationStatus.Failed : status;
        }, cancellationToken);

    public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
        RunAsync("remove", async (manager, token) =>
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
            var error = result.ExtendedErrorCode?.HResult ?? 0;
            await RecordNativeErrorAsync("remove", error).ConfigureAwait(false);
            var status = ConvertDeploymentError(error);
            return status == PackageOperationStatus.Completed && FindInstalled(manager) is not null
                ? PackageOperationStatus.Failed : status;
        }, cancellationToken);

    private async Task<PackageOperationStatus> RunAsync(string operationName,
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
            await RecordNativeErrorAsync(operationName, exception.HResult).ConfigureAwait(false);
            return ConvertDeploymentError(exception.HResult);
        }
        finally
        {
            _deployment.Release();
        }
    }

    private Task RecordNativeErrorAsync(string operation, int code)
    {
        // Deployment still reports its original result if the log is unavailable.
        return code < 0 ? diagnostics.RecordAsync("install", operation + "-native-error", nativeError: code)
            : Task.CompletedTask;
    }

    internal static Package? FindInstalled(PackageManager manager) =>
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
        unchecked((int)0x80070005) or ElevationRequired or PackagedServiceRequiresAdmin => PackageOperationStatus.AccessDenied,
        unchecked((int)0x80073CFD) => PackageOperationStatus.PrerequisiteFailed,
        unchecked((int)0x80073CFF) => PackageOperationStatus.PolicyBlocked,
        unchecked((int)0x80073CF3) => PackageOperationStatus.DependencyFailed,
        unchecked((int)0x80070422) => PackageOperationStatus.ServiceDisabled,
        unchecked((int)0x80073CF6) => PackageOperationStatus.RegistrationFailed,
        unchecked((int)0x80073CF9) => PackageOperationStatus.DeploymentFailed,
        unchecked((int)0x800B0109) => PackageOperationStatus.UntrustedCertificate,
        unchecked((int)0x800704C7) or unchecked((int)0x80073CF8) => PackageOperationStatus.Cancelled,
        unchecked((int)0x80073D02) => PackageOperationStatus.Busy,
        _ when WindowsPackageDiskSpace.IsDiskFull(code) => PackageOperationStatus.InsufficientSpace,
        _ => PackageOperationStatus.Failed
    };
}
