using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    private static string ReadFixture(string name)
    {
        using var stream = typeof(WallpaperRenderingTests).Assembly.GetManifestResourceStream(
            $"ChatGPTDesktopManager.Windows.Tests.Fixtures.{name}.html")
            ?? throw new InvalidDataException("Embedded browser fixture missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<JsonDocument> RunFixtureAsync(string html, CancellationToken token, bool benchmark = false)
    {
        var chromium = Environment.GetEnvironmentVariable(HeadlessBrowserSetting)!;
        var profile = Directory.CreateTempSubdirectory("desktop-manager-synthetic-");
        try
        {
            var endpoint = $"/result/{Guid.NewGuid():N}";
            var process = await RunHeadlessChromiumWithResultAsync(chromium, profile.FullName,
                html.Replace("__RESULT_PATH__", InlineScriptString(endpoint), StringComparison.Ordinal),
                endpoint, token, benchmark);
            Assert.True(process.ExitCode is null or 0, $"Headless browser failed ({process.ExitCode}).");
            Assert.True(process.FixtureState == "complete", ReadFailure(process));
            return ReadHeadlessResult(process);
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    private static string CompileFixture(string name, string wallpaper, ThemePalette? palette = null) =>
        ReadFixture(name)
            .Replace("__VERIFY__", palette is null ? WallpaperStyle.VerifyFunction :
                $"(percent => {WallpaperStyle.VerifyFunction}(percent, {JsonSerializer.Serialize(WallpaperStyle.PaletteExpectation(palette))}))",
                StringComparison.Ordinal)
            .Replace("__TINT_CHECK__", WallpaperStyle.TintFunction, StringComparison.Ordinal)
            .Replace("__TINTS__", JsonSerializer.Serialize(new[] { 0, 30, 60, 100 }.Select(RenderTint)), StringComparison.Ordinal)
            .Replace("__WALLPAPER__", InlineScriptString(wallpaper), StringComparison.Ordinal);

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM for the control fixture.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_preserves_control_feedback_and_clears_structural_layers_in_each_theme()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        var styles = await ImportWallpaperStylesAsync(timeout.Token);
        using var result = await RunFixtureAsync(CompileFixture("InteractionSurfaces", styles.Wallpaper), timeout.Token);
        Assert.Equal(12, result.RootElement.GetProperty("cases").GetArrayLength());
        Assert.Equal(17, result.RootElement.GetProperty("structure").GetArrayLength());
        Assert.Equal(23, result.RootElement.GetProperty("protectedSurfaces").GetArrayLength());
        Assert.Equal(2, result.RootElement.GetProperty("idleControls").GetArrayLength());
        Assert.Equal(20, result.RootElement.GetProperty("controlStates").GetArrayLength());
        if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_TEST_METRICS") is { Length: > 0 } directory)
        {
            var path = Path.Combine(directory, "wallpaper-controls.json");
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await JsonSerializer.SerializeAsync(output, result.RootElement, cancellationToken: timeout.Token);
        }
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM for the synthetic workload.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public Task Headless_chromium_long_conversation_scroll_route_switches_and_wallpaper_lifecycle() =>
        MeasureLongConversationAsync(null);

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM for the colored synthetic workload.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public Task Headless_chromium_long_conversation_with_palette_and_large_wallpaper() =>
        MeasureLongConversationAsync(ThemePalette.Tidepool);

    private static async Task MeasureLongConversationAsync(ThemePalette? palette)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var styles = await ImportLargeWallpaperStylesAsync(token, palette);
        var alternate = await ImportWallpaperStylesAsync(token, palette);
        var html = CompileFixture("LongConversation", styles.Wallpaper, palette)
            .Replace("__ALTERNATE__", InlineScriptString(alternate.Wallpaper), StringComparison.Ordinal);
        using var document = await RunFixtureAsync(html, token, benchmark: true);
        var data = document.RootElement;
        Assert.True(data.GetProperty("elements").GetInt32() >= 20_000);
        Assert.Equal(0, data.GetProperty("sliderDecodes").GetInt32());
        Assert.Equal(0, data.GetProperty("navigationWrites").GetInt32());
        Assert.Equal(0, data.GetProperty("remainingSheets").GetInt32());
        Assert.Equal(0, data.GetProperty("remainingRows").GetInt32());
        Assert.True(data.GetProperty("restored").GetBoolean());
        Assert.Equal(12, data.GetProperty("virtualized").GetProperty("frames").GetInt32());
        var queries = data.GetProperty("verification").GetProperty("queries");
        Assert.True(queries.GetArrayLength() > 0);
        // Full verification checks paint twice, once on each side of image decoding.
        Assert.All(queries.EnumerateArray(), query => Assert.InRange(query.GetProperty("calls").GetInt32(), 1, 2));
        foreach (var state in new[] { "plain", "applied", "paused", "resumed", "restored" })
        {
            var run = data.GetProperty("states").GetProperty(state);
            Assert.Equal(32, run.GetProperty("scroll").GetProperty("frames").GetInt32());
            Assert.Equal(8, run.GetProperty("switch").GetProperty("frames").GetInt32());
            Assert.Equal(8, run.GetProperty("history").GetProperty("frames").GetInt32());
            Assert.Equal(8, run.GetProperty("settings").GetProperty("frames").GetInt32());
            Assert.Equal(8, run.GetProperty("sidebar").GetProperty("frames").GetInt32());
            Assert.Equal(8, run.GetProperty("conversation").GetProperty("frames").GetInt32());
            Assert.True(run.GetProperty("reachedBothEnds").GetBoolean());
        }

        if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_TEST_METRICS") is { Length: > 0 } directory)
        {
            var path = Path.Combine(directory, palette is null ? "wallpaper.json" : "palette-workload.json");
            var report = new
            {
                scope = "synthetic Chromium, software rendering, no live applications",
                palette = palette?.Id,
                fixture = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    ReadFixture("LongConversation").ReplaceLineEndings("\n")))),
                browser = FileVersionInfo.GetVersionInfo(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)!).FileVersion,
                wallpaperCharacters = styles.Wallpaper.Length,
                data
            };
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await JsonSerializer.SerializeAsync(output, report, cancellationToken: token);
        }
    }
}
