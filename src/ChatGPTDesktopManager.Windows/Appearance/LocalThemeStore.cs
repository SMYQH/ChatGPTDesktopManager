using System.IO.Compression;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using Windows.Graphics.Imaging;

namespace ChatGPTDesktopManager.Windows.Appearance;

public sealed class LocalThemeStore(string directory, IThemeArchiveImporter importer) : IThemeStore
{
    private readonly string _directory = Path.GetFullPath(directory);

    public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<ThemeManifest>>(async () =>
        {
            var themes = new List<ThemeManifest>();
            if (!Directory.Exists(_directory))
                return themes;
            RejectLink(_directory);
            foreach (var path in Directory.EnumerateFiles(_directory, "*.zip"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Path.GetFileNameWithoutExtension(path);
                if (!ThemeManifest.IsIdentifier(id))
                    continue;
                try
                {
                    RejectLink(path);
                    await using var stream = Open(path);
                    if (stream.Length is < 22 or > SafeThemeArchiveImporter.MaximumArchiveBytes)
                        continue;

                    // The library is committed by this adapter. Do not decode images just to list it.
                    await SafeThemeArchiveImporter.ValidateCentralDirectoryAsync(stream, cancellationToken).ConfigureAwait(false);
                    stream.Position = 0;
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    if (zip.GetEntry("manifest.json") is not { } entry)
                        continue;
                    var manifest = await SafeThemeArchiveImporter.ReadManifestAsync(entry, cancellationToken).ConfigureAwait(false);
                    if (manifest.Id == id)
                        themes.Add(manifest);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    // A damaged item must not hide the rest of the library.
                }
            }
            return themes.OrderBy(theme => theme.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }, cancellationToken);

    public Task<ValidatedTheme> LoadAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(id, async (file, token) =>
        {
            var theme = await importer.ImportAsync(file, token).ConfigureAwait(false);
            if (theme.Manifest.Id != id)
                throw new InvalidDataException("The theme identity changed.");
            return theme;
        }, cancellationToken);

    public Task<SoftwareBitmap?> LoadPreviewAsync(string id, (uint Width, uint Height) pixelBounds,
        CancellationToken cancellationToken) =>
        ReadAsync(id, (file, token) => SafeThemeArchiveImporter.LoadPreviewAsync(file, id, pixelBounds, token), cancellationToken);

    public Task SaveAsync(ValidatedTheme theme, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var path = GetPath(theme.Manifest.Id);
            Directory.CreateDirectory(_directory);
            RejectLink(_directory);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
                throw new ThemeAlreadyExistsException();

            var staged = Path.Combine(_directory, $".theme-{Guid.NewGuid():N}.part");
            try
            {
                await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, useAsync: true))
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    await using (var metadata = zip.CreateEntry("manifest.json", CompressionLevel.NoCompression).Open())
                    {
                        await JsonSerializer.SerializeAsync(metadata, theme.Manifest,
                            ThemeManifestJson.Default.ThemeManifest, cancellationToken).ConfigureAwait(false);
                    }

                    if (theme.Manifest.Wallpaper is { } pathInArchive)
                    {
                        await using var image = zip.CreateEntry(pathInArchive, CompressionLevel.NoCompression).Open();
                        await image.WriteAsync(theme.WallpaperBytes, cancellationToken).ConfigureAwait(false);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Move(staged, path);
                }
                catch (IOException) when (File.Exists(path))
                {
                    throw new ThemeAlreadyExistsException();
                }
            }
            finally
            {
                File.Delete(staged);
            }
        }, cancellationToken);

    private Task<T> ReadAsync<T>(string id, Func<Stream, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var path = GetPath(id);
            RejectLink(_directory);
            RejectLink(path);
            await using var file = Open(path);
            return await read(file, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private string GetPath(string id) => ThemeManifest.IsIdentifier(id)
        ? Path.Combine(_directory, id + ".zip")
        : throw new ArgumentException("Invalid theme identifier.", nameof(id));

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A theme path is a reparse point.");
    }
}
