using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class LocalDownloadCacheManager(LocalDownloadSettings settings)
{
    public Task<DownloadPreferences> SavePreferencesAsync(DownloadPreferences downloads, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using var operation = settings.AcquirePackageOperation();
            var current = await settings.ReadAsync(cancellationToken).ConfigureAwait(false);
            var source = LocalDownloadSettings.ValidateLocalDirectory(current.Downloads.CacheDirectory);
            var destination = LocalDownloadSettings.ValidateLocalDirectory(downloads.CacheDirectory);
            var next = current with { Downloads = downloads with { CacheDirectory = destination } };
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(source))
            {
                await settings.WriteAsync(next, cancellationToken).ConfigureAwait(false);
                return next.Downloads;
            }

            Directory.CreateDirectory(destination);
            var additions = new List<string>();
            var originals = new List<string>();
            try
            {
                foreach (var partial in Directory.EnumerateFiles(source, "ChatGPT-*.msix.partial.msix"))
                {
                    var validator = partial + ".etag";
                    if (!PackageResumeRecord.IsOwnedPartial(partial, validator, downloads.ResumeAfterRestart))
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
            return next.Downloads;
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
