using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using Windows.Graphics.Imaging;

namespace ChatGPTDesktopManager.Windows.Appearance;

public sealed class SafeThemeArchiveImporter : IThemeArchiveImporter
{
    public const int MaximumArchiveBytes = 32 * 1024 * 1024;
    private const int MaximumFileCount = 32;
    private const int MaximumImageBytes = 10 * 1024 * 1024;
    private const int MaximumManifestBytes = 32 * 1024;
    private const long MaximumExpandedBytes = 64 * 1024 * 1024;
    private const int EndRecordBytes = 22;
    private readonly Func<ReadOnlyMemory<byte>, string, CancellationToken, Task> _validateWallpaper;
    private byte[]? _validatedWallpaperHash;

    public SafeThemeArchiveImporter() : this(WindowsWallpaperDecoder.ValidateAsync) { }

    internal SafeThemeArchiveImporter(Func<ReadOnlyMemory<byte>, string, CancellationToken, Task> validateWallpaper) =>
        _validateWallpaper = validateWallpaper;

    public Task<ValidatedTheme> ImportAsync(Stream archive, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var contents = await ReadArchiveAsync(archive, cancellationToken).ConfigureAwait(false);
            if (contents.Format is { } format)
                await ValidateWallpaperAsync(contents.Wallpaper, format, cancellationToken).ConfigureAwait(false);
            return new ValidatedTheme(contents.Manifest, contents.Wallpaper);
        }, cancellationToken);

    public Task<ValidatedTheme> ImportWallpaperAsync(Stream image, string name, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var bytes = await ReadBoundedAsync(image, MaximumImageBytes, cancellationToken).ConfigureAwait(false);
            var extension = WindowsWallpaperDecoder.DetectImageFormat(bytes.Span);
            var manifest = new ThemeManifest(ThemeManifest.CurrentSchema, Guid.NewGuid().ToString("N"), name,
                "", $"assets/wallpaper.{extension}");
            manifest.Validate();
            await ValidateWallpaperAsync(bytes, extension, cancellationToken).ConfigureAwait(false);
            return new ValidatedTheme(manifest, bytes);
        }, cancellationToken);

    private async Task ValidateWallpaperAsync(ReadOnlyMemory<byte> wallpaper, string format, CancellationToken cancellationToken)
    {
        // Remember only the latest successful image fingerprint.
        var hash = SHA256.HashData(wallpaper.Span);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _validatedWallpaperHash) is { } previous
            && CryptographicOperations.FixedTimeEquals(previous, hash))
            return;

        await _validateWallpaper(wallpaper, format, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref _validatedWallpaperHash, hash);
    }

    internal static async Task<SoftwareBitmap?> LoadPreviewAsync(
        Stream archive, string id, (uint Width, uint Height) pixelBounds, CancellationToken cancellationToken)
    {
        var contents = await ReadArchiveAsync(archive, cancellationToken).ConfigureAwait(false);
        if (contents.Manifest.Id != id)
            throw new InvalidDataException("The theme identity changed.");

        if (contents.Format is not { } format)
            return null;

        return await WindowsWallpaperDecoder.CreatePreviewAsync(contents.Wallpaper, format, pixelBounds, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<(ThemeManifest Manifest, ReadOnlyMemory<byte> Wallpaper, string? Format)> ReadArchiveAsync(
        Stream archive, CancellationToken cancellationToken)
    {
        if (!archive.CanSeek)
            throw new InvalidDataException("A staged, seekable theme archive is required.");
        if (archive.Length is < EndRecordBytes or > MaximumArchiveBytes)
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

        if (!entries.TryGetValue("manifest.json", out var manifestEntry))
            throw new InvalidDataException("Missing or oversized theme manifest.");
        var manifest = await ReadManifestAsync(manifestEntry, cancellationToken).ConfigureAwait(false);

        if (manifest.Wallpaper is not { } wallpaper)
        {
            if (entries.Count != 1)
                throw new InvalidDataException("The archive includes undeclared assets.");
            return (manifest, ReadOnlyMemory<byte>.Empty, null);
        }

        if (entries.Count != 2 || !entries.TryGetValue(wallpaper, out var image))
            throw new InvalidDataException("The wallpaper path does not match the archive assets.");

        await using var entryStream = image.Open();
        var content = await ReadDeclaredLengthAsync(entryStream, (int)image.Length, cancellationToken).ConfigureAwait(false);
        var format = WindowsWallpaperDecoder.DetectImageFormat(content.Span);
        if (!wallpaper.EndsWith("." + format, StringComparison.Ordinal) && !(format == "jpg" && wallpaper.EndsWith(".jpeg", StringComparison.Ordinal)))
            throw new InvalidDataException("The wallpaper format does not match its extension.");
        return (manifest, content, format);
    }

    internal static async Task<ThemeManifest> ReadManifestAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Missing or oversized theme manifest.");

        try
        {
            await using var stream = entry.Open();
            var bytes = await ReadDeclaredLengthAsync(stream, (int)entry.Length, cancellationToken).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize(bytes.Span, ThemeManifestJson.Default.ThemeManifest)
                ?? throw new InvalidDataException("Invalid theme manifest.");
            manifest.Validate();
            return manifest;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid theme manifest JSON.", error);
        }
    }

    internal static async Task ValidateCentralDirectoryAsync(Stream archive, CancellationToken cancellationToken)
    {
        var length = archive.Length;
        if (length < EndRecordBytes)
            throw new InvalidDataException("Invalid theme archive directory.");

        // ZIPs written by the local library have no archive comment.
        var footer = new byte[EndRecordBytes];
        archive.Position = length - footer.Length;
        await archive.ReadExactlyAsync(footer, cancellationToken).ConfigureAwait(false);
        if (TryValidateEndRecord(footer, length))
            return;

        var tail = new byte[(int)Math.Min(length, EndRecordBytes + ushort.MaxValue)];
        archive.Position = length - tail.Length;
        await archive.ReadExactlyAsync(tail, cancellationToken).ConfigureAwait(false);
        if (!TryValidateEndRecord(tail, length))
            throw new InvalidDataException("Invalid theme archive directory.");
    }

    private static bool TryValidateEndRecord(ReadOnlySpan<byte> tail, long archiveLength)
    {
        for (var i = tail.Length - EndRecordBytes; i >= 0; i--)
        {
            var record = tail[i..];
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06054b50
                || EndRecordBytes + BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length)
                continue;

            var entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != entries
                || entries is < 1 or > MaximumFileCount || size > 1024 * 1024
                || (long)offset + size != archiveLength - record.Length)
                throw new InvalidDataException("Invalid theme archive directory.");
            return true;
        }
        return false;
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
