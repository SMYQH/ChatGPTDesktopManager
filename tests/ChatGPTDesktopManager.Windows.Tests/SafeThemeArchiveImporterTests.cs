using System.IO.Compression;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class SafeThemeArchiveImporterTests
{
    [Fact]
    public async Task Supports_a_valid_plain_theme()
    {
        using var zip = Archive(new[] { ("manifest.json", Manifest(1)) });
        var result = await new SafeThemeArchiveImporter().ImportAsync(zip, TestContext.Current.CancellationToken);
        Assert.Equal("sample", result.Manifest.Id);
        Assert.True(result.WallpaperBytes.IsEmpty);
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

    private static MemoryStream Archive((string Path, string Data)[] items)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var item in items)
            {
                using var writer = new StreamWriter(zip.CreateEntry(item.Path).Open());
                writer.Write(item.Data);
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static string Manifest(int version, string? wallpaper = null) =>
        System.Text.Json.JsonSerializer.Serialize(new { schemaVersion = version, id = "sample",
            name = "Sample", css = "body {color: #abc}", wallpaper });
}
