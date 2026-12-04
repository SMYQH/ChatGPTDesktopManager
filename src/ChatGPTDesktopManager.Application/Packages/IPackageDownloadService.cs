using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public interface IPackageDownloadService
{
    Task DownloadAsync(PackageRelease release, string destinationPath, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken);
}
