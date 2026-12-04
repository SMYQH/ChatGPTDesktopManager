using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public interface IReleaseCatalog
{
    Task<PackageRelease?> GetLatestAsync(PackageArchitecture architecture, CancellationToken cancellationToken);
}
