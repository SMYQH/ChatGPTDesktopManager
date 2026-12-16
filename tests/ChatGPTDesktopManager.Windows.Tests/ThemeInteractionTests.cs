using System.IO.Compression;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    private static async Task<string> CompileThemeSurfacesAsync(CancellationToken token)
    {
        var wallpaper = await ImportTestWallpaperAsync(token);
        var packs = new List<object>();
        foreach (var palette in ThemePalette.All.Cast<ThemePalette?>().Prepend(null))
        {
            packs.Add(new
            {
                id = palette?.Id ?? "native",
                alone = palette is null ? "" : Render(writer =>
                    WallpaperStyle.WriteCss(ValidatedTheme.FromPalette(palette), writer, token)),
                withImage = Render(writer => WallpaperStyle.WriteCss(wallpaper.WithPalette(palette), writer, token)),
                expected = palette is null ? null : WallpaperStyle.PaletteExpectation(palette)
            });
        }

        var archives = new List<object>();
        foreach (var mode in new[] { "light", "dark" })
        foreach (var image in new[] { false, true })
        {
            var palette = ThemePalette.Iris;
            var ink = (mode == "light" ? palette.Light : palette.Dark).Ink;
            var css = mode == "light" ? "body { color:#fff; background-color:#000; font-family:monospace }" :
                "body { color:#000; background-color:#fff; font-family:monospace }";
            var path = image ? wallpaper.Manifest.Wallpaper : null;
            using var source = new MemoryStream();
            using (var zip = new ZipArchive(source, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var manifest = zip.CreateEntry("manifest.json").Open())
                    JsonSerializer.Serialize(manifest, new { schemaVersion = 1, id = "contrast", name = "Contrast", css, wallpaper = path });
                if (path is not null)
                {
                    using var stream = zip.CreateEntry(path).Open();
                    stream.Write(wallpaper.WallpaperBytes.Span);
                }
            }
            source.Position = 0;
            var imported = await new SafeThemeArchiveImporter().ImportAsync(source, token);
            archives.Add(new
            {
                mode, image, palette = palette.Id,
                ink = $"rgb({ink >> 16}, {ink >> 8 & 255}, {ink & 255})",
                css = Render(writer => WallpaperStyle.WriteCss(imported.WithPalette(palette), writer, token)),
                original = Render(writer => WallpaperStyle.WriteCss(imported, writer, token))
            });
        }

        return ReadFixture("ThemeSurfaces")
            .Replace("__ARCHIVES__", JsonSerializer.Serialize(archives), StringComparison.Ordinal)
            .Replace("__PACKS__", JsonSerializer.Serialize(packs), StringComparison.Ordinal)
            .Replace("__VERIFY__", WallpaperStyle.VerifyFunction, StringComparison.Ordinal)
            .Replace("__TINT_CHECK__", WallpaperStyle.TintFunction, StringComparison.Ordinal)
            .Replace("__TINTS__", JsonSerializer.Serialize(new[] { 0, 30, 60, 100 }.Select(RenderTint)), StringComparison.Ordinal);
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM for the theme interaction fixture.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_activates_every_fixture_button_and_detects_click_shields_and_opaque_paint()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var html = await CompileThemeSurfacesAsync(token);
        using var result = await RunFixtureAsync(html, token, benchmark: true);
        var root = result.RootElement;
        var ids = ReadStrings(root.GetProperty("ids"));
        var plan = ReadStrings(root.GetProperty("plan"));
        Assert.True(ids.Length >= 54);
        Assert.Equal(ids, plan.Distinct().Order(StringComparer.Ordinal));
        var cases = root.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(3 * (4 + 5 * ThemePalette.All.Count), cases.Length);
        foreach (var mode in new[] { "light", "dark", "system" })
        foreach (var id in ThemePalette.All.Select(p => p.Id).Prepend("native"))
        {
            var expected = new int?[] { null, 0, 30, 60, 100 };
            var matching = cases.Where(c => c.GetProperty("mode").GetString() == mode &&
                c.GetProperty("palette").GetString() == id);
            Assert.Equal(id == "native" ? expected[1..] : expected,
                matching.Select(c => c.GetProperty("transparency").Deserialize<int?>()));
        }
        Assert.All(cases, c => Assert.Equal(plan.Length, c.GetProperty("clicks").GetInt32()));
        if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_TEST_METRICS") is { Length: > 0 } directory)
        {
            await using var output = new FileStream(Path.Combine(directory, "theme-clicks.json"), FileMode.CreateNew, FileAccess.Write);
            await JsonSerializer.SerializeAsync(output, root, cancellationToken: token);
        }
    }
}
