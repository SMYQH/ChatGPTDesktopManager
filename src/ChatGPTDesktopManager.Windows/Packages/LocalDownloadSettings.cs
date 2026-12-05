using System.Text.Json;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class LocalDownloadSettings(string stateDirectory)
{
    private readonly string _root = Path.GetFullPath(stateDirectory);
    private string SettingsPath => Path.Combine(_root, "updates.json");

    public FileStream AcquirePackageOperation()
    {
        Directory.CreateDirectory(_root);
        return new FileStream(Path.Combine(_root, "package-operation.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    public async Task<UserUpdatePreferences> ReadAsync(CancellationToken cancellationToken)
    {
        var fallback = new UserUpdatePreferences(new DownloadPreferences(Path.Combine(_root, "Downloads")));
        try
        {
            await using var file = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            if (file.Length > 16 * 1024)
                return fallback;

            var saved = await JsonSerializer.DeserializeAsync(file, UpdatePreferencesJson.Default.UserUpdatePreferences,
                cancellationToken).ConfigureAwait(false);
            if (saved?.Downloads?.CacheDirectory is null || !Enum.IsDefined(saved.ChatGptMode))
                return fallback;

            ValidateLocalDirectory(saved.Downloads.CacheDirectory);
            return saved;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
            or JsonException or ArgumentException)
        {
            return fallback;
        }
    }

    public Task SaveUpdateModeAsync(UserUpdatePreferences preferences, CancellationToken cancellationToken) =>
        WriteAsync(preferences, cancellationToken);

    internal async Task WriteAsync(UserUpdatePreferences preferences, CancellationToken cancellationToken)
    {
        ValidateLocalDirectory(preferences.Downloads.CacheDirectory);
        var staged = Path.Combine(_root, $"updates-{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(file, preferences, UpdatePreferencesJson.Default.UserUpdatePreferences,
                    cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    internal static string ValidateLocalDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Select a directory on a local fixed drive.", nameof(path));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var volume = Path.GetPathRoot(full)!;
        if (full.Length <= volume.Length || new DriveInfo(volume).DriveType != DriveType.Fixed
            || full.Split(Path.DirectorySeparatorChar).Contains("bak", StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Select a directory on a local fixed drive.", nameof(path));

        for (var dir = new DirectoryInfo(full); dir.Parent is not null; dir = dir.Parent)
        {
            if (!dir.Exists)
            {
                if (File.Exists(dir.FullName))
                    throw new ArgumentException("Select a directory on a local fixed drive.", nameof(path));
                continue;
            }
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Select a directory without links.", nameof(path));
        }
        return full;
    }
}
