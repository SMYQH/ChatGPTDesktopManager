using System.Buffers;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

/// <summary>
/// Keeps the transparency chosen for each theme in one small JSON file. A file that cannot be read
/// or does not match the schema falls back to the default, and the next write replaces it.
/// </summary>
public sealed class LocalWallpaperTransparencyStore : IWallpaperTransparencyStore
{
    private const int MaximumBytes = 64 * 1024;
    private const int SchemaVersion = 1;

    private readonly string _path;
    private readonly SemaphoreSlim _access = new(1);

    public LocalWallpaperTransparencyStore(string directory) =>
        _path = Path.Combine(Path.GetFullPath(directory), "wallpaper-transparency.json");

    public async Task<int?> ReadAsync(string themeId, CancellationToken cancellationToken)
    {
        var id = RequireIdentifier(themeId);
        await _access.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReadAll().TryGetValue(id, out var value) ? value : (int?)null, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _access.Release();
        }
    }

    public async Task WriteAsync(string themeId, int? transparency, CancellationToken cancellationToken)
    {
        var id = RequireIdentifier(themeId);
        if (transparency is { } value)
            WallpaperTransparency.EnsureValid(value);

        await _access.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => Write(id, transparency), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _access.Release();
        }
    }

    private void Write(string id, int? transparency)
    {
        var themes = ReadAll();
        if (transparency is { } value)
            themes[id] = value;
        else
            themes.Remove(id);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteStartObject("themes");
            foreach (var entry in themes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteStartObject(entry.Key);
                writer.WriteNumber("transparency", entry.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > MaximumBytes)
            throw new InvalidDataException("The transparency preferences exceeded the size limit.");

        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        RejectLinks(_path);
        var staged = Path.Combine(directory, $".transparency-{Guid.NewGuid():N}.part");
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(buffer.WrittenSpan);
                output.Flush(flushToDisk: true);
            }

            File.Move(staged, _path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    private Dictionary<string, int> ReadAll()
    {
        var themes = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            RejectLinks(_path);
            if (!File.Exists(_path))
                return themes;

            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaximumBytes)
                return [];

            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != SchemaVersion
                || !root.TryGetProperty("themes", out var entries) || entries.ValueKind != JsonValueKind.Object)
                return [];

            foreach (var entry in entries.EnumerateObject())
            {
                if (!ThemeManifest.IsIdentifier(entry.Name) || entry.Value.ValueKind != JsonValueKind.Object
                    || !entry.Value.TryGetProperty("transparency", out var value) || value.ValueKind != JsonValueKind.Number
                    || !value.TryGetInt32(out var transparency) || !WallpaperTransparency.IsValid(transparency))
                    return [];

                themes[entry.Name] = transparency;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or FormatException or ArgumentException)
        {
            // An unreadable file must not block the interface; the next write replaces it.
            return [];
        }

        return themes;
    }

    private static string RequireIdentifier(string themeId) => ThemeManifest.IsIdentifier(themeId)
        ? themeId
        : throw new ArgumentException("Invalid theme identifier.", nameof(themeId));

    private static void RejectLinks(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists)
            RejectLink(file.FullName);
        for (var directory = file.Directory; directory is not null; directory = directory.Parent)
            if (directory.Exists)
                RejectLink(directory.FullName);
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A transparency preferences path is a reparse point.");
    }
}
