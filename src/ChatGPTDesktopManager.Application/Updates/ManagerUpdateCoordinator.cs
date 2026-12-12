namespace ChatGPTDesktopManager.Application.Updates;

public sealed record ManagerRelease(Version Version, Uri ReleasePage, string PackageFileName, string? PackageSha256 = null,
    long PackageSize = 0);

public interface IManagerReleaseCatalog
{
    Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken);
}

public enum ManagerUpdateStatus { Unavailable, Current, Available }

public sealed class ManagerUpdateCoordinator(IManagerReleaseCatalog catalog, Version installed)
{
    public Version InstalledVersion { get; } = installed;

    public async Task<(ManagerUpdateStatus Status, ManagerRelease? Release)> CheckAsync(CancellationToken cancellationToken)
    {
        var release = await catalog.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (release is null)
            return (ManagerUpdateStatus.Unavailable, null);
        if (release.Version <= InstalledVersion)
            return (ManagerUpdateStatus.Current, release);
        return (ManagerUpdateStatus.Available, release);
    }
}
