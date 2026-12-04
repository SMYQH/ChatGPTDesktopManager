using System.Security.Cryptography;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Community;

namespace ChatGPTDesktopManager.Application.Community;

public sealed record CommunityCatalog(DateTimeOffset ExpiresAt, IReadOnlyList<CommunityThemeEntry> Entries);

public interface ICommunityThemeCatalog
{
    Task<CommunityCatalog> GetAsync(CancellationToken cancellationToken);
}

public interface ICommunityThemeTransport
{
    Task<Stream> OpenAsync(Uri fixedPackageUri, CancellationToken cancellationToken);
}

public sealed class CommunityThemeDownloadService(
    string source, Uri downloadRoot, ICommunityThemeCatalog catalog, ICommunityThemeTransport transport,
    IThemeArchiveImporter importer, IThemeStore store, TimeProvider clock)
{
    public async Task<IReadOnlyList<CommunityThemeEntry>> ListAsync(CancellationToken cancellationToken)
    {
        var result = await catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        var remaining = result.ExpiresAt - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromDays(7) || result.Entries.Count > 500)
            throw new InvalidDataException("The community catalog is stale or exceeds its limits.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var versions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in result.Entries)
        {
            entry.Validate(source, downloadRoot);
            if (!ids.Add(entry.Id) || !versions.Add(entry.VersionId))
                throw new InvalidDataException("The community catalog contains duplicate themes.");
        }
        return result.Entries;
    }

    public async Task<ValidatedTheme> DownloadAndValidateAsync(string versionId, bool confirmed,
        CancellationToken cancellationToken)
    {
        if (!confirmed || !CommunityThemeEntry.IsVersionId(versionId))
            throw new InvalidOperationException("A selected catalog version and user confirmation are required.");

        var entries = await ListAsync(cancellationToken).ConfigureAwait(false);
        var entry = entries.SingleOrDefault(item => item.VersionId == versionId)
            ?? throw new InvalidDataException("The selected version is no longer in the catalog.");
        await using var package = await transport.OpenAsync(entry.DownloadUri, cancellationToken).ConfigureAwait(false);
        var bytes = new byte[checked((int)entry.Size + 1)];
        var read = await package.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (read != entry.Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0, read)),
            Convert.FromHexString(entry.Sha256)))
            throw new InvalidDataException("The community theme failed integrity validation.");

        using var archive = new MemoryStream(bytes, 0, read, writable: false);
        var theme = await importer.ImportAsync(archive, cancellationToken).ConfigureAwait(false);
        if (theme.Manifest.Id != entry.Id)
            throw new InvalidDataException("The theme identity differs from the catalog.");
        await store.SaveAsync(theme, cancellationToken).ConfigureAwait(false);
        return theme;
    }
}
