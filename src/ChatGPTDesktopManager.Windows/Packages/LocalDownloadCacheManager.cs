using System.Globalization;
using System.Net.Http.Headers;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class LocalDownloadCacheManager(LocalDownloadSettings settings)
{
    public Task SavePreferencesAsync(DownloadPreferences downloads, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using var operation = settings.AcquirePackageOperation();
            var current = await settings.ReadAsync(cancellationToken).ConfigureAwait(false);
            var source = LocalDownloadSettings.ValidateLocalDirectory(current.Downloads.CacheDirectory);
            var destination = LocalDownloadSettings.ValidateLocalDirectory(downloads.CacheDirectory);
            var next = current with { Downloads = downloads with { CacheDirectory = destination } };
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(source) || !downloads.ResumeAfterRestart)
            {
                await settings.WriteAsync(next, cancellationToken).ConfigureAwait(false);
                return;
            }

            Directory.CreateDirectory(destination);
            var additions = new List<string>();
            var originals = new List<string>();
            try
            {
                foreach (var partial in Directory.EnumerateFiles(source, "ChatGPT-*.msix.partial.msix"))
                {
                    var validator = partial + ".etag";
                    if (!IsOwnedPartial(partial, validator))
                        continue;

                    await CopyAsync(partial, destination, additions, cancellationToken).ConfigureAwait(false);
                    await CopyAsync(validator, destination, additions, cancellationToken).ConfigureAwait(false);
                    originals.Add(partial);
                    originals.Add(validator);
                }

                await settings.WriteAsync(next, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                foreach (var path in additions)
                    RemoveCopy(path);
                throw;
            }

            foreach (var path in originals)
                RemoveCopy(path);
        }, cancellationToken);

    private static void RemoveCopy(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A locked redundant copy can remain without changing the active cache.
        }
    }

    internal static bool IsOwnedPartial(string partial, string metadata)
    {
        var file = new FileInfo(partial);
        var etag = new FileInfo(metadata);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || !etag.Exists
            || (etag.Attributes & FileAttributes.ReparsePoint) != 0 || etag.Length is <= 0 or > 4096)
            return false;

        var fields = File.ReadAllText(metadata).Split('|', 4);
        return fields.Length == 4 && Enum.TryParse<PackageArchitecture>(fields[0], out var architecture)
            && Enum.IsDefined(architecture) && Version.TryParse(fields[1], out var version) && version.Revision >= 0
            && long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            && total is > 0 and <= PackageRelease.MaximumPackageBytes && file.Length > 0 && file.Length <= total
            && EntityTagHeaderValue.TryParse(fields[3], out var tag) && !tag.IsWeak && tag.Tag != "*"
            && file.Name == $"ChatGPT-{PackageRelease.GetArchitectureLabel(architecture)}-{version}.msix.partial.msix";
    }

    private static async Task CopyAsync(string source, string directory, List<string> additions,
        CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(source);
        var target = Path.Combine(directory, name);
        var staged = Path.Combine(directory, $".{Guid.NewGuid():N}.part");
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true);
        if (new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace < input.Length)
            throw new IOException("The new cache does not have enough available space.");

        try
        {
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, target);
            additions.Add(target);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
