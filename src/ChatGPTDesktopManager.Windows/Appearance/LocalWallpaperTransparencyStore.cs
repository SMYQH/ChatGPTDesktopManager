using System.Buffers;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

/// <summary>
/// Keeps the transparency chosen for each theme in one small JSON file. A file that cannot be read
/// or does not match the schema falls back to the default, and the next write replaces it.
/// </summary>
public sealed class LocalWallpaperTransparencyStore : IWallpaperTransparencyStore, IThemePaletteStore
{
    private sealed record Preferences(Dictionary<string, int> Themes, ThemePalette? Palette);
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
            return await Task.Run(() => ReadAll().Themes.TryGetValue(id, out var value) ? value : (int?)null, cancellationToken)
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

        await UpdateAsync(settings =>
        {
            if (transparency is { } saved)
                settings.Themes[id] = saved;
            else
                settings.Themes.Remove(id);
            return settings;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ThemePalette?> ReadPaletteAsync(CancellationToken cancellationToken)
    {
        await _access.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReadAll(requireAccess: true).Palette, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _access.Release();
        }
    }

    public Task WritePaletteAsync(ThemePalette? palette, CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings with { Palette = palette }, cancellationToken);

    private async Task UpdateAsync(Func<Preferences, Preferences> change, CancellationToken cancellationToken)
    {
        await _access.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A transient read failure must not discard unrelated settings during a write.
            await Task.Run(() => Write(change(ReadAll(requireAccess: true))), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _access.Release();
        }
    }

    private void Write(Preferences settings)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            if (settings.Palette is { } palette)
                writer.WriteString("palette", palette.Id);
            writer.WriteStartObject("themes");
            foreach (var entry in settings.Themes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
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

    private Preferences ReadAll(bool requireAccess = false)
    {
        var themes = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            RejectLinks(_path);
            if (!File.Exists(_path))
                return new(themes, null);

            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaximumBytes)
                return new([], null);

            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != SchemaVersion
                || !root.TryGetProperty("themes", out var entries) || entries.ValueKind != JsonValueKind.Object)
                return new([], null);

            foreach (var entry in entries.EnumerateObject())
            {
                if (!ThemeManifest.IsIdentifier(entry.Name) || entry.Value.ValueKind != JsonValueKind.Object
                    || !entry.Value.TryGetProperty("transparency", out var value) || value.ValueKind != JsonValueKind.Number
                    || !value.TryGetInt32(out var transparency) || !WallpaperTransparency.IsValid(transparency))
                    return new([], null);

                themes[entry.Name] = transparency;
            }
            var palette = root.TryGetProperty("palette", out var id) && id.ValueKind == JsonValueKind.String
                ? ThemePalette.All.FirstOrDefault(item => id.ValueEquals(item.Id))
                : null;
            return new(themes, palette);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or ArgumentException
            || !requireAccess && error is IOException or UnauthorizedAccessException)
        {
            // An unreadable file must not block the interface; the next write replaces it.
            return new([], null);
        }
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
