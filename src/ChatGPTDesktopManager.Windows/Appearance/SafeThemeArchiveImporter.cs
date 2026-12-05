using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

public sealed class SafeThemeArchiveImporter : IThemeArchiveImporter
{
    public const int MaximumArchiveBytes = 32 * 1024 * 1024;
    private const int MaximumFileCount = 32;
    private const int MaximumImageBytes = 10 * 1024 * 1024;
    private const int MaximumManifestBytes = 32 * 1024;
    private const long MaximumExpandedBytes = 64 * 1024 * 1024;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    public Task<ValidatedTheme> ImportAsync(Stream archive, CancellationToken cancellationToken) =>
        Task.Run(() => ImportCoreAsync(archive, cancellationToken), cancellationToken);

    public Task<ValidatedTheme> ImportWallpaperAsync(Stream image, string name, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var bytes = await ReadBoundedAsync(image, MaximumImageBytes, cancellationToken).ConfigureAwait(false);
            var extension = WindowsWallpaperDecoder.DetectImageFormat(bytes.Span);
            var manifest = new ThemeManifest(ThemeManifest.CurrentSchema, Guid.NewGuid().ToString("N"), name,
                "", $"assets/wallpaper.{extension}");
            manifest.Validate();
            await WindowsWallpaperDecoder.ValidateAsync(bytes, extension, cancellationToken).ConfigureAwait(false);
            return new ValidatedTheme(manifest, bytes);
        }, cancellationToken);

    private static async Task<ValidatedTheme> ImportCoreAsync(Stream archive, CancellationToken cancellationToken)
    {
        if (!archive.CanSeek)
            throw new InvalidDataException("A staged, seekable theme archive is required.");
        if (archive.Length is < 22 or > MaximumArchiveBytes)
            throw new InvalidDataException("The theme archive exceeds its size limits.");

        await ValidateCentralDirectoryAsync(archive, cancellationToken).ConfigureAwait(false);
        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 1 or > MaximumFileCount)
            throw new InvalidDataException("Invalid theme archive entry count.");

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType is not (0 or 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
                || !(entry.FullName == "manifest.json" || ThemeManifest.IsWallpaperPath(entry.FullName))
                || !entries.TryAdd(entry.FullName, entry)
                || entry.Length < 1 || entry.Length > MaximumImageBytes
                || entry.CompressedLength <= 0 || entry.Length / (double)entry.CompressedLength > 200
                || (total += entry.Length) > MaximumExpandedBytes)
                throw new InvalidDataException("Invalid theme archive entry.");
        }

        if (!entries.TryGetValue("manifest.json", out var manifestEntry) || manifestEntry.Length > MaximumManifestBytes)
            throw new InvalidDataException("Missing or oversized theme manifest.");

        ThemeManifest manifest;
        try
        {
            await using var stream = manifestEntry.Open();
            var bytes = await ReadDeclaredLengthAsync(stream, (int)manifestEntry.Length, cancellationToken).ConfigureAwait(false);
            using var properties = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            if (properties.RootElement.ValueKind != JsonValueKind.Object
                || properties.RootElement.EnumerateObject().GroupBy(property => property.Name).Any(group => group.Count() > 1))
                throw new InvalidDataException("Invalid theme manifest keys.");
            manifest = JsonSerializer.Deserialize<ThemeManifest>(bytes.Span, JsonOptions)
                ?? throw new InvalidDataException("Invalid theme manifest.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid theme manifest JSON.", error);
        }
        manifest.Validate();

        if (manifest.Wallpaper is not { } wallpaper)
        {
            if (entries.Count != 1)
                throw new InvalidDataException("The archive includes undeclared assets.");
            return new ValidatedTheme(manifest, ReadOnlyMemory<byte>.Empty);
        }

        if (entries.Count != 2 || !entries.TryGetValue(wallpaper, out var image))
            throw new InvalidDataException("The wallpaper path does not match the archive assets.");

        await using var entryStream = image.Open();
        var content = await ReadDeclaredLengthAsync(entryStream, (int)image.Length, cancellationToken).ConfigureAwait(false);
        var format = WindowsWallpaperDecoder.DetectImageFormat(content.Span);
        if (!wallpaper.EndsWith("." + format, StringComparison.Ordinal) && !(format == "jpg" && wallpaper.EndsWith(".jpeg", StringComparison.Ordinal)))
            throw new InvalidDataException("The wallpaper format does not match its extension.");
        await WindowsWallpaperDecoder.ValidateAsync(content, format, cancellationToken).ConfigureAwait(false);
        return new ValidatedTheme(manifest, content);
    }

    internal static async Task ValidateCentralDirectoryAsync(Stream archive, CancellationToken cancellationToken)
    {
        var tailLength = (int)Math.Min(archive.Length, 65557);
        var tail = new byte[tailLength];
        archive.Position = archive.Length - tailLength;
        await archive.ReadExactlyAsync(tail, cancellationToken).ConfigureAwait(false);
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != 0x06054b50
                || i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) != tail.Length)
                continue;

            var entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 4)) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 8)) != entries
                || entries is < 1 or > MaximumFileCount || size > 1024 * 1024
                || (long)offset + size != archive.Length - tailLength + i)
                break;
            return;
        }
        throw new InvalidDataException("Invalid theme archive directory.");
    }

    private static async Task<ReadOnlyMemory<byte>> ReadDeclaredLengthAsync(
        Stream stream, int length, CancellationToken cancellationToken)
    {
        // Read one extra byte to reject data beyond the declared length.
        var bytes = new byte[length + 1];
        var read = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken)
            .ConfigureAwait(false);
        if (read != length)
            throw new InvalidDataException("The theme entry does not match its declared length.");
        return bytes.AsMemory(0, length);
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBoundedAsync(
        Stream stream, int limit, CancellationToken cancellationToken)
    {
        if (stream.CanSeek)
        {
            var length = stream.Length - stream.Position;
            if (length < 0 || length > limit)
                throw new InvalidDataException("The theme entry exceeds its size limit.");

            return await ReadDeclaredLengthAsync(stream, (int)length, cancellationToken).ConfigureAwait(false);
        }

        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) is var read && read > 0)
        {
            if (output.Length + read > limit)
                throw new InvalidDataException("The theme entry exceeds its size limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
