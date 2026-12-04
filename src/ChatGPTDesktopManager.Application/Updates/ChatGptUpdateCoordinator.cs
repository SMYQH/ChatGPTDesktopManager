using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Updates;

public sealed record ChatGptReleaseStatus(Version? Installed, PackageRelease? Available)
{
    public bool CanInstall => Available is not null && (Installed is null || Available.Version > Installed);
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
        var latest = catalog.GetLatestAsync(architecture, cancellationToken);
        await Task.WhenAll(installed, latest).ConfigureAwait(false);
        return new ChatGptReleaseStatus(await installed.ConfigureAwait(false), await latest.ConfigureAwait(false));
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
