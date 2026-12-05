using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public sealed class InsufficientPackageSpaceException(Exception? inner = null) :
    IOException("Not enough space to download or stage the package.", inner);

public sealed class PackageRevisionChangedException() : IOException("The remote package revision changed.");

public interface IPackageDownloadService
{
    Task DownloadAsync(PackageRelease release, string destinationPath, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken);
}
