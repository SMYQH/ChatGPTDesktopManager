using System.Net.Http;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Updates;

public enum ChatGptReleaseCheckFailure { None, SourceUnavailable, TimedOut, InvalidMetadata }

public sealed record ChatGptReleaseStatus(Version? Installed, PackageRelease? Available,
    ChatGptReleaseCheckFailure Failure = ChatGptReleaseCheckFailure.None)
{
    public bool CanInstall => Failure == ChatGptReleaseCheckFailure.None
        && Available is not null && (Installed is null || Available.Version > Installed);
}

public sealed class ChatGptUpdateCoordinator(
    PackageArchitecture architecture,
    IReleaseCatalog catalog,
    IChatGptInstallation installation,
    IPackageDownloadService download,
    IPackageVerifier verifier,
    IChatGptPackageInstaller installer,
    string downloadDirectory)
{
    public async Task<ChatGptReleaseStatus> CheckAsync(CancellationToken cancellationToken)
    {
        var installed = installation.GetInstalledVersionAsync(cancellationToken);
        var latest = CheckCatalogAsync(cancellationToken);
        await Task.WhenAll(installed, latest).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var (release, failure) = await latest.ConfigureAwait(false);
        return new ChatGptReleaseStatus(await installed.ConfigureAwait(false), release, failure);
    }

    private async Task<(PackageRelease? Release, ChatGptReleaseCheckFailure Failure)> CheckCatalogAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return (await catalog.GetLatestAsync(architecture, cancellationToken).ConfigureAwait(false),
                ChatGptReleaseCheckFailure.None);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, ChatGptReleaseCheckFailure.TimedOut);
        }
        catch (InvalidDataException)
        {
            return (null, ChatGptReleaseCheckFailure.InvalidMetadata);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return (null, ChatGptReleaseCheckFailure.SourceUnavailable);
        }
    }

    public async Task<PackageOperationStatus> InstallAsync(PackageRelease release, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? mayInstall = null)
    {
        if (release.Architecture != architecture)
            return PackageOperationStatus.InvalidPackage;

        var architectureLabel = PackageRelease.GetArchitectureLabel(architecture);
        var destination = Path.Combine(downloadDirectory, $"ChatGPT-{architectureLabel}-{release.Version}.msix");
        try
        {
            await download.DownloadAsync(release, destination, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (InsufficientPackageSpaceException)
        {
            return PackageOperationStatus.InsufficientSpace;
        }

        var result = await verifier.VerifyAsync(destination, release, cancellationToken).ConfigureAwait(false);
        return result.IsValid
            ? await installer.InstallAsync(destination, release, cancellationToken, mayInstall).ConfigureAwait(false)
            : PackageOperationStatus.InvalidPackage;
    }
}
