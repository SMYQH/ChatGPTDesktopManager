using System.Net.Http;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Updates;

public enum ChatGptReleaseCheckFailure { None, SourceUnavailable, TimedOut, InvalidMetadata }

public sealed record ChatGptReleaseStatus(Version? Installed, PackageRelease? Available,
    ChatGptReleaseCheckFailure Failure = ChatGptReleaseCheckFailure.None, NetworkFailure? NetworkError = null)
{
    public bool CanInstall => Failure == ChatGptReleaseCheckFailure.None
        && Available is not null && (Installed is null || Available.Version > Installed);
}

public sealed record ChatGptInstallResult(PackageOperationStatus Status, Version? Installed = null,
    PackageVerificationFailure? VerificationFailure = null, NetworkFailure? NetworkError = null);

public sealed class ChatGptUpdateCoordinator(
    PackageArchitecture architecture,
    IReleaseCatalog catalog,
    IChatGptInstallation installation,
    IPackageDownloadService download,
    IChatGptPackageInstaller installer,
    string downloadDirectory, Action<string>? removeInstalledDownload = null)
{
    public Task<ChatGptReleaseStatus> CheckAsync(CancellationToken cancellationToken) =>
        CheckAsync(architecture, catalog, installation, cancellationToken);

    public async Task<ChatGptReleaseStatus> CheckForInstalledUpdateAsync(CancellationToken cancellationToken)
    {
        var installed = await installation.GetInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (installed is null)
            return new ChatGptReleaseStatus(null, null);

        var (release, failure, network) = await CheckCatalogAsync(architecture, catalog, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new ChatGptReleaseStatus(installed, release, failure, network);
    }

    public static async Task<ChatGptReleaseStatus> CheckAsync(PackageArchitecture architecture, IReleaseCatalog catalog,
        IChatGptInstallation installation, CancellationToken cancellationToken)
    {
        var installed = installation.GetInstalledVersionAsync(cancellationToken);
        var latest = CheckCatalogAsync(architecture, catalog, cancellationToken);
        await Task.WhenAll(installed, latest).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var (release, failure, network) = await latest.ConfigureAwait(false);
        return new ChatGptReleaseStatus(await installed.ConfigureAwait(false), release, failure, network);
    }

    private static async Task<(PackageRelease? Release, ChatGptReleaseCheckFailure Failure, NetworkFailure? Network)> CheckCatalogAsync(
        PackageArchitecture architecture, IReleaseCatalog catalog, CancellationToken cancellationToken)
    {
        try
        {
            return (await catalog.GetLatestAsync(architecture, cancellationToken).ConfigureAwait(false),
                ChatGptReleaseCheckFailure.None, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, ChatGptReleaseCheckFailure.TimedOut, null);
        }
        catch (InvalidDataException)
        {
            return (null, ChatGptReleaseCheckFailure.InvalidMetadata, null);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return (null, ChatGptReleaseCheckFailure.SourceUnavailable, NetworkFailure.From(error));
        }
    }

    public Task<ChatGptInstallResult> InstallAsync(PackageRelease release, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken) => DeployAsync(release, progress, cancellationToken, null);

    public async Task<ChatGptInstallResult> UpdateInstalledAsync(PackageRelease release, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>> mayUpdate)
    {
        try
        {
            return await DeployAsync(release, progress, cancellationToken, mayUpdate).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is (HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                or OperationCanceledException))
        {
            return new(PackageOperationStatus.Failed, NetworkError: NetworkFailure.From(error));
        }
    }

    private async Task<ChatGptInstallResult> DeployAsync(PackageRelease release, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? mayUpdate)
    {
        if (release.Architecture != architecture)
            return new(PackageOperationStatus.InvalidPackage, VerificationFailure: PackageVerificationFailure.Architecture);

        var installed = await installation.GetInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        if (installed is null && mayUpdate is not null)
            return new(PackageOperationStatus.NotInstalled);
        if (installed >= release.Version)
            return new(PackageOperationStatus.AlreadyCurrent, installed);

        var architectureLabel = PackageRelease.GetArchitectureLabel(architecture);
        var destination = Path.Combine(downloadDirectory, $"ChatGPT-{architectureLabel}-{release.Version}.msix");
        PackageOperationStatus status;
        try
        {
            await download.DownloadAsync(release, destination, progress, cancellationToken).ConfigureAwait(false);
            Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = mayUpdate is null ? null : async token =>
            {
                var current = await installation.GetInstalledVersionAsync(token).ConfigureAwait(false);
                if (current is null)
                    return PackageOperationStatus.NotInstalled;
                if (current >= release.Version)
                    return PackageOperationStatus.AlreadyCurrent;
                return await mayUpdate(token).ConfigureAwait(false) ? null : PackageOperationStatus.Busy;
            };
            status = await installer.InstallAsync(destination, release, cancellationToken, checkDeployment).ConfigureAwait(false);
        }
        catch (InsufficientPackageSpaceException)
        {
            return new(PackageOperationStatus.InsufficientSpace);
        }
        catch (PackageRevisionChangedException)
        {
            return new(PackageOperationStatus.SourceChanged);
        }
        catch (PackageVerificationException error)
        {
            return new(PackageOperationStatus.InvalidPackage, VerificationFailure: error.Failure);
        }

        if (status == PackageOperationStatus.AlreadyCurrent)
        {
            installed = await installation.GetInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
            return new(installed is null ? PackageOperationStatus.NotInstalled : status, installed);
        }

        if (status == PackageOperationStatus.Completed)
            removeInstalledDownload?.Invoke(destination);
        return new(status, status == PackageOperationStatus.Completed ? release.Version : null);
    }
}
