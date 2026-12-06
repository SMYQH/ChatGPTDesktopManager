using System.IO.Compression;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class SafeThemeArchiveImporterTests
{
    private const int MiB = 1024 * 1024;
    private const string WallpaperPath = "assets/wallpaper.png";
    private static readonly byte[] Wallpaper = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAMSURBVBhXY3jmkwYAA7QBmW1qK80AAAAASUVORK5CYII=");

    [Fact]
    public async Task Supports_a_valid_plain_theme()
    {
        using var zip = Archive(new[] { ("manifest.json", Manifest(1)) });
        var result = await new SafeThemeArchiveImporter().ImportAsync(zip, TestContext.Current.CancellationToken);
        Assert.Equal("sample", result.Manifest.Id);
        Assert.True(result.WallpaperBytes.IsEmpty);
    }

    [Fact]
    public async Task Local_library_skips_a_theme_with_duplicate_manifest_keys()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var valid = Archive(new[] { ("manifest.json", Manifest(1)) });
            using var duplicate = Archive(new[] { ("manifest.json",
                """{"schemaVersion":1,"id":"duplicate","name":"First","css":"","\u006eame":"Second"}""") });
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "sample.zip"), valid.ToArray(), token);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "duplicate.zip"), duplicate.ToArray(), token);
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(directory.FullName, importer);

            await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(duplicate, token));
            var listed = Assert.Single(await store.ListAsync(token));
            Assert.Equal("sample", listed.Id);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Checks_the_end_record_without_reading_theme_payloads()
    {
        using var zip = Archive(new[] { ("manifest.json", Manifest(1)) });
        using var archive = new CountingArchive(zip.ToArray());

        await SafeThemeArchiveImporter.ValidateCentralDirectoryAsync(archive, TestContext.Current.CancellationToken);

        Assert.Equal(22, archive.BytesRead);
    }

    [Fact]
    public async Task Supports_a_valid_archive_with_a_comment()
    {
        using var zip = Archive(new[] { ("manifest.json", Manifest(1)) }, comment: "Example wallpaper pack.");

        var result = await new SafeThemeArchiveImporter().ImportAsync(zip, TestContext.Current.CancellationToken);

        Assert.Equal("sample", result.Manifest.Id);
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task Preserves_wallpaper_bytes_from_stored_and_deflated_entries(CompressionLevel compression)
    {
        using var archive = ArchiveWithWallpaper(Wallpaper, compression);

        var result = await new SafeThemeArchiveImporter().ImportAsync(archive, TestContext.Current.CancellationToken);

        Assert.Equal(Wallpaper, result.WallpaperBytes.ToArray());
    }

    [Fact]
    public async Task Loading_a_saved_theme_reuses_validation_only_for_identical_wallpaper_bytes()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var validations = 0;
            var importer = new SafeThemeArchiveImporter((bytes, format, cancellationToken) =>
            {
                validations++;
                return WindowsWallpaperDecoder.ValidateAsync(bytes, format, cancellationToken);
            });
            var store = new LocalThemeStore(directory.FullName, importer);
            using var original = ArchiveWithWallpaper(Wallpaper, CompressionLevel.Optimal);
            var theme = await importer.ImportAsync(original, token);
            await store.SaveAsync(theme, token);

            var loaded = await store.LoadAsync(theme.Manifest.Id, token);

            Assert.Equal(Wallpaper, loaded.WallpaperBytes.ToArray());
            Assert.Equal(1, validations);

            var damagedWallpaper = Wallpaper.ToArray();
            // Invalidate the PNG width while keeping the image byte count.
            damagedWallpaper[16] = 0xff;
            using var replacement = ArchiveWithWallpaper(damagedWallpaper, CompressionLevel.NoCompression);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, theme.Manifest.Id + ".zip"), replacement.ToArray(), token);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(theme.Manifest.Id, token));
            Assert.Equal(2, validations);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Imports_the_remaining_bytes_of_a_seekable_wallpaper_stream()
    {
        using var image = new MemoryStream();
        image.WriteByte(0);
        image.Write(Wallpaper);
        image.Position = 1;

        var result = await new SafeThemeArchiveImporter().ImportWallpaperAsync(image, "Wallpaper",
            TestContext.Current.CancellationToken);

        Assert.Equal(Wallpaper, result.WallpaperBytes.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creates_a_preview_for_a_local_theme_with_wallpaper(bool withWallpaper)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var importer = new SafeThemeArchiveImporter();
            using var image = new MemoryStream(Wallpaper);
            using var archive = Archive(new[] { ("manifest.json", Manifest(1)) });
            var theme = withWallpaper
                ? await importer.ImportWallpaperAsync(image, "Wallpaper", token)
                : await importer.ImportAsync(archive, token);
            var store = new LocalThemeStore(directory.FullName, importer);
            await store.SaveAsync(theme, token);

            using var preview = await store.LoadPreviewAsync(theme.Manifest.Id, (600, 180), token);

            if (withWallpaper)
            {
                Assert.NotNull(preview);
                Assert.Equal(1, preview.PixelWidth);
                Assert.Equal(1, preview.PixelHeight);
            }
            else
                Assert.Null(preview);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Refuses_a_DreamSkin_gallery_layout()
    {
        using var zip = Archive(new[]
        {
            ("manifest.json", """{"packageVersion":1}"""),
            ("theme.json", """{"schemaVersion":1,"id":"sample","name":"Sample"}"""),
            ("background.png", "placeholder"),
            ("theme.css", "body { color: #abc; }")
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SafeThemeArchiveImporter().ImportAsync(zip, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("/assets/outside.png")]
    [InlineData("C:/file.png")]
    [InlineData("assets/../outside.png")]
    [InlineData("manifest.json")]
    public async Task Refuses_invalid_or_duplicate_paths(string path)
    {
        using var zip = Archive(new[] { ("manifest.json", Manifest(1)), (path, "padding") });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SafeThemeArchiveImporter().ImportAsync(zip, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Refuses_an_unknown_schema_and_a_corrupt_wallpaper()
    {
        using var version = Archive(new[] { ("manifest.json", Manifest(2)) });
        using var image = Archive(new[] { ("manifest.json", Manifest(1, "assets/cover.png")), ("assets/cover.png", "invalid image") });
        using var missing = Archive(new[] { ("manifest.json", Manifest(1, "assets/cover.png")) });
        var importer = new SafeThemeArchiveImporter();
        foreach (var archive in new[] { version, image, missing })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                importer.ImportAsync(archive, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Refuses_excessive_entry_compression()
    {
        var items = new[] { ("manifest.json", Manifest(1) + new string(' ', 30_000)) };
        using var stored = Archive(items, CompressionLevel.NoCompression);
        using var compressed = Archive(items, CompressionLevel.Optimal);
        var importer = new SafeThemeArchiveImporter();
        var token = TestContext.Current.CancellationToken;

        Assert.Equal("sample", (await importer.ImportAsync(stored, token)).Manifest.Id);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(compressed, token));
        Assert.Equal("Invalid theme archive entry.", error.Message);
    }

    [Theory]
    [InlineData(1, 10 * MiB + 1, CompressionLevel.NoCompression)]
    [InlineData(7, 10 * MiB, CompressionLevel.Fastest)]
    public async Task Refuses_entries_over_the_individual_or_total_expanded_size_limit(
        int imageCount, int bytesPerImage, CompressionLevel compression)
    {
        using var archive = ArchiveWithImageEntries(imageCount, bytesPerImage, compression);
        Assert.True(archive.Length <= 32 * MiB);
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.All(zip.Entries, entry =>
                Assert.True(entry.Length <= 200 * entry.CompressedLength));
        }
        archive.Position = 0;

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SafeThemeArchiveImporter().ImportAsync(archive, TestContext.Current.CancellationToken));
        Assert.Equal("Invalid theme archive entry.", error.Message);
    }

    private static MemoryStream Archive((string Path, string Data)[] items,
        CompressionLevel compression = CompressionLevel.Optimal, string? comment = null)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (comment is not null)
                zip.Comment = comment;
            foreach (var item in items)
            {
                using var writer = new StreamWriter(zip.CreateEntry(item.Path, compression).Open());
                writer.Write(item.Data);
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream ArchiveWithWallpaper(ReadOnlySpan<byte> wallpaper, CompressionLevel compression)
    {
        var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                writer.Write(Manifest(1, WallpaperPath));

            using var image = zip.CreateEntry(WallpaperPath, compression).Open();
            image.Write(wallpaper);
        }
        archive.Position = 0;
        return archive;
    }

    private static MemoryStream ArchiveWithImageEntries(int imageCount, int bytesPerImage, CompressionLevel compression)
    {
        var stream = new MemoryStream();
        var block = new byte[16 * 1024];
        new Random(0).NextBytes(block);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                writer.Write(Manifest(1, "assets/wallpaper-0.png"));

            for (var index = 0; index < imageCount; index++)
            {
                using var entry = zip.CreateEntry($"assets/wallpaper-{index}.png", compression).Open();
                for (var remaining = bytesPerImage; remaining > 0; remaining -= block.Length)
                    entry.Write(block, 0, Math.Min(block.Length, remaining));
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static string Manifest(int version, string? wallpaper = null) =>
        System.Text.Json.JsonSerializer.Serialize(new { schemaVersion = version, id = "sample",
            name = "Sample", css = "body {color: #abc}", wallpaper });

    private sealed class CountingArchive(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public int BytesRead { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = Read(buffer.Span);
            BytesRead += read;
            return ValueTask.FromResult(read);
        }
    }
}
