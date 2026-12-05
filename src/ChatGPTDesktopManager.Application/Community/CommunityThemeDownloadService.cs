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
    // Reserve the final byte of the buffer to detect a response longer than the declared package.
    Task<int> ReadPackageAsync(Uri fixedPackageUri, Memory<byte> buffer, CancellationToken cancellationToken);
}

public sealed class CommunityThemeDownloadService(
    string source, Uri downloadRoot, ICommunityThemeCatalog catalog, ICommunityThemeTransport transport,
    IThemeArchiveImporter importer, IThemeStore store, TimeProvider clock)
{
    public async Task<IReadOnlyList<CommunityThemeEntry>> ListAsync(CancellationToken cancellationToken)
    {
        var result = await catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        var remaining = result.ExpiresAt - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromDays(7) || result.Entries is not { Count: <= 500 })
            throw new InvalidDataException("The community catalog is stale or exceeds its limits.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var versions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in result.Entries)
        {
            if (entry is null)
                throw new InvalidDataException("The community catalog contains an empty entry.");
            entry.Validate(source, downloadRoot);
            if (!ids.Add(entry.Id) || !versions.Add(entry.VersionId))
                throw new InvalidDataException("The community catalog contains duplicate themes.");
        }
        return result.Entries;
    }

    public async Task<ValidatedTheme> DownloadAndValidateAsync(CommunityThemeEntry selected, bool confirmed,
        CancellationToken cancellationToken)
    {
        if (!confirmed || !CommunityThemeEntry.IsVersionId(selected.VersionId))
            throw new InvalidOperationException("A selected catalog version and user confirmation are required.");

        var entries = await ListAsync(cancellationToken).ConfigureAwait(false);
        var entry = entries.SingleOrDefault(item => item.VersionId == selected.VersionId);
        if (entry is null || entry != selected)
            throw new InvalidDataException("The selected community version has changed or is unavailable.");
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = new byte[checked((int)entry.Size + 1)];
        var read = await transport.ReadPackageAsync(entry.DownloadUri, bytes, cancellationToken).ConfigureAwait(false);
        if (read != entry.Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0, read)),
            Convert.FromHexString(entry.Sha256)))
            throw new InvalidDataException("The community theme failed integrity validation.");

        using var archive = new MemoryStream(bytes, 0, read, writable: false);
        var theme = await importer.ImportAsync(archive, cancellationToken).ConfigureAwait(false);
        if (theme.Manifest.Id != entry.Id)
            throw new InvalidDataException("The theme identity differs from the catalog.");
        cancellationToken.ThrowIfCancellationRequested();
        await store.SaveAsync(theme, cancellationToken).ConfigureAwait(false);
        return theme;
    }
}
