using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    private const string HeadlessBrowserSetting = "DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM";
    private const string FixtureRoute = "/wallpaper-rendering.html";
    private const int AdjustedTransparency = 60;
    private const int LargeWallpaperWidth = 1280;
    private const int LargeWallpaperHeight = 720;
    private const int LargeWallpaperBase64Characters = 3_000_000;
    private const string InstalledComposerStyle = """
        [data-composer-layout] {
            background: transparent;
            backdrop-filter: blur(12px);
        }
        """;
    private const string InstalledSummaryStyle = """
        [data-summary-panel-variant="summary"] {
            position: absolute;
            top: 120px;
            right: 20px;
            width: 200px;
            height: 80px;
            z-index: 1;
            background: white;
        }
        [data-summary-panel-variant="summary"] > header,
        [data-summary-panel-variant="summary"] div > header {
            position: absolute;
            left: 0;
            width: 40px;
            height: 20px;
            background: white;
        }
        [data-summary-panel-variant="summary"] > header { top: 0; }
        [data-summary-panel-variant="summary"] div > header { top: 30px; }
        [data-summary-panel-variant="summary"] header::before {
            content: "";
            position: absolute;
            inset: 0;
            background: white;
        }
        """;

    public static bool HeadlessChromiumRequested =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(HeadlessBrowserSetting));

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM to the Chromium executable to run the headless regression.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_renders_the_compiled_wallpaper_and_restores_the_fixture()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var executable = Path.GetFullPath(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)
            ?? throw new InvalidOperationException($"{HeadlessBrowserSetting} is not set."));
        Assert.True(File.Exists(executable), $"Chromium executable does not exist: {executable}");

        // The real wallpapers exceed three million base64 characters, so this fixture must too.
        var styles = await ImportLargeWallpaperStylesAsync(token);
        var adjustedTint = RenderTint(AdjustedTransparency);
        var transparentTint = RenderTint(WallpaperTransparency.Maximum);
        var opaqueTint = RenderTint(WallpaperTransparency.Minimum);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-");
        try
        {
            var resultPath = $"/result/{Guid.NewGuid():N}";
            var fixture = BuildHeadlessFixture(styles, adjustedTint, transparentTint, opaqueTint, resultPath);

            HeadlessProcessResult process;
            try
            {
                process = await RunHeadlessChromiumWithResultAsync(executable, profile.FullName, fixture, resultPath,
                    token);
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Headless Chromium did not finish within 60 seconds: {executable}");
            }

            Assert.True(process.ExitCode is null or 0,
                $"Headless Chromium failed.\n{process.StandardError}\n{process.StandardOutput}\n{ReadFailure(process)}");
            Assert.True(process.FixtureState == "complete",
                $"Headless fixture did not reach its completion marker.\n{process.StandardError}\n" +
                $"{process.StandardOutput}\n{ReadFailure(process)}");

            using var result = ReadHeadlessResult(process);
            var root = result.RootElement;
            Assert.True(root.GetProperty("surfaceReady").GetBoolean());
            Assert.Equal("background-missing", root.GetProperty("before").GetString());
            Assert.Equal("background-missing", root.GetProperty("tintWithoutWallpaper").GetString());
            Assert.Equal("verified", root.GetProperty("appliedTint").GetString());
            Assert.Equal("verified", root.GetProperty("applied").GetString());
            Assert.Equal("surface-missing", root.GetProperty("tintBetweenRoutes").GetString());
            Assert.Equal("surface-missing", root.GetProperty("tintWithCssHiddenRoute").GetString());
            Assert.Equal("surface-missing", root.GetProperty("tintWithCollapsedRoute").GetString());
            Assert.Equal("surface-missing", root.GetProperty("tintWithOffscreenRoute").GetString());
            Assert.Equal("verified", root.GetProperty("tintAfterRouteReturns").GetString());
            Assert.Equal("color(srgb 1 1 1 / 0.7)", root.GetProperty("defaultBackground").GetString());
            Assert.Equal(new[] { "rgba(0, 0, 0, 0)", "rgba(0, 0, 0, 0)", "none", "none",
                    "rgba(0, 0, 0, 0)", "color(srgb 1 1 1 / 0.8)", "rgb(200, 200, 200)" },
                ReadStrings(root.GetProperty("appliedChrome")));
            Assert.False(root.GetProperty("openedMenuHidden").GetBoolean());
            Assert.Equal("color(srgb 1 1 1 / 0.8)", root.GetProperty("openedMenuBackground").GetString());
            Assert.Equal("verified", root.GetProperty("openedMenu").GetString());
            foreach (var obstruction in root.GetProperty("menuStripObstructions").EnumerateObject())
                Assert.True(obstruction.Value.GetString() == "background-covered",
                    $"The wallpaper probe missed {obstruction.Name} on the menu strip: {obstruction.Value}");
            Assert.Equal(0, root.GetProperty("obstructedMenuDecodes").GetInt32());
            Assert.Equal("verified", root.GetProperty("clearedMenuStrip").GetString());
            Assert.Equal("background-missing", root.GetProperty("wallpaperRemovedDuringDecode").GetString());
            Assert.Equal("background-covered", root.GetProperty("opaqueTintDuringDecode").GetString());
            Assert.Equal("background-covered", root.GetProperty("settingsOpenedDuringDecode").GetString());
            Assert.Equal("verified", root.GetProperty("expanded").GetString());
            Assert.Empty(ReadStrings(root.GetProperty("clearLayerGeometryReads")));
            Assert.Equal("background-covered", root.GetProperty("obstructed").GetString());
            Assert.Equal("verified", root.GetProperty("offscreenOpaqueSettings").GetString());
            Assert.Equal("verified", root.GetProperty("cleared").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedComposer").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedComposerDisclaimer").GetString());
            Assert.Equal("verified", root.GetProperty("clearedComposerDisclaimer").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedFooter").GetString());
            Assert.Equal("verified", root.GetProperty("clearedFooter").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedDiffRow").GetString());
            Assert.Equal("verified", root.GetProperty("clearedDiffRow").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedMainContentTopFade").GetString());
            Assert.Equal("verified", root.GetProperty("clearedMainContentTopFade").GetString());
            foreach (var layer in root.GetProperty("appliedStructuralPaint").EnumerateObject())
                Assert.True(ReadStrings(layer.Value).SequenceEqual(["rgba(0, 0, 0, 0)", "none"]),
                    $"{layer.Name} still paints over the wallpaper: {layer.Value}");
            Assert.Equal("background-covered", root.GetProperty("staleVerify").GetString());
            Assert.Equal("background-covered", root.GetProperty("staleTint").GetString());
            Assert.Equal("background-covered", root.GetProperty("overriddenTintPropertyVerify").GetString());
            Assert.Equal("background-covered", root.GetProperty("overriddenTintPropertyTint").GetString());
            Assert.Equal("verified", root.GetProperty("adjustedTint").GetString());
            Assert.Equal("color(srgb 1 1 1 / 0.4)", root.GetProperty("adjustedBackground").GetString());
            Assert.Equal("background-covered", root.GetProperty("overriddenTint").GetString());
            Assert.Equal("verified", root.GetProperty("darkTint").GetString());
            Assert.Equal("color(srgb 0 0 0 / 0.4)", root.GetProperty("darkBackground").GetString());
            Assert.Equal("verified", root.GetProperty("transparentTint").GetString());
            Assert.Equal("verified", root.GetProperty("transparent").GetString());
            Assert.Equal("rgba(0, 0, 0, 0)", root.GetProperty("transparentBackground").GetString());
            Assert.Equal("verified", root.GetProperty("opaqueTint").GetString());
            Assert.Equal("verified", root.GetProperty("opaque").GetString());
            Assert.Equal("color(srgb 1 1 1)", root.GetProperty("opaqueBackground").GetString());
            Assert.True(root.GetProperty("restoredSurfaceReady").GetBoolean());
            Assert.Equal("background-missing", root.GetProperty("restored").GetString());
            Assert.Equal(ReadStrings(root.GetProperty("beforeChrome")),
                ReadStrings(root.GetProperty("restoredChrome")));
            foreach (var layer in root.GetProperty("beforeStructuralPaint").EnumerateObject())
            {
                Assert.False(ReadStrings(layer.Value).SequenceEqual(["rgba(0, 0, 0, 0)", "none"]),
                    $"{layer.Name} did not paint before applying the wallpaper.");
                Assert.Equal(ReadStrings(layer.Value),
                    ReadStrings(root.GetProperty("restoredStructuralPaint").GetProperty(layer.Name)));
            }
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM to the Chromium executable to run the headless regression.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_screenshot_composites_wallpaper_under_chrome_and_structural_surfaces()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var executable = Path.GetFullPath(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)
            ?? throw new InvalidOperationException($"{HeadlessBrowserSetting} is not set."));
        Assert.True(File.Exists(executable), $"Chromium executable does not exist: {executable}");

        var styles = await ImportWallpaperStylesAsync(token);
        var adjustedTint = RenderTint(AdjustedTransparency);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-pixels-");
        try
        {
            var fixturePath = Path.Combine(profile.FullName, "wallpaper-rendering.html");
            await File.WriteAllTextAsync(fixturePath,
                BuildHeadlessFixture(styles, adjustedTint, RenderTint(WallpaperTransparency.Maximum),
                    RenderTint(WallpaperTransparency.Minimum)), token);

            var applied = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "applied", token);
            AssertWallpaperPixels(applied, Color.FromRgb(255, 102, 102), Color.FromRgb(102, 102, 255),
                "applied");

            var appliedDark = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "applied-dark", token);
            AssertWallpaperPixels(appliedDark, Color.FromRgb(153, 0, 0), Color.FromRgb(0, 0, 153),
                "applied-dark");

            var restored = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "restored", token);
            AssertWallpaperPixels(restored, Colors.White, Colors.White, "restored");
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Headless Chromium screenshots did not finish within 60 seconds: {executable}");
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM to the Chromium executable to run the headless regression.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_clears_the_installed_light_composer_blur_at_60_percent_and_restores_it()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var executable = Path.GetFullPath(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)
            ?? throw new InvalidOperationException($"{HeadlessBrowserSetting} is not set."));
        Assert.True(File.Exists(executable), $"Chromium executable does not exist: {executable}");

        var styles = await ImportWallpaperStylesAsync(token);
        var adjustedTint = RenderTint(AdjustedTransparency);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-composer-");
        try
        {
            var resultPath = $"/result/{Guid.NewGuid():N}";
            // The installed shadow is not asserted: only a painted stripe would make its exact value part of this regression.
            var fixture = BuildHeadlessFixture(styles, adjustedTint, RenderTint(WallpaperTransparency.Maximum),
                RenderTint(WallpaperTransparency.Minimum), resultPath, reproduceInstalledComposerBlur: true);

            HeadlessProcessResult process;
            try
            {
                process = await RunHeadlessChromiumWithResultAsync(executable, profile.FullName, fixture, resultPath,
                    token);
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Headless Chromium did not finish within 60 seconds: {executable}");
            }

            Assert.True(process.ExitCode is null or 0,
                $"Headless Chromium failed.\n{process.StandardError}\n{process.StandardOutput}\n{ReadFailure(process)}");
            Assert.True(process.FixtureState == "complete",
                $"Headless fixture did not reach its completion marker.\n{process.StandardError}\n" +
                $"{process.StandardOutput}\n{ReadFailure(process)}");

            using var result = ReadHeadlessResult(process);
            var root = result.RootElement;
            var fixturePath = Path.Combine(profile.FullName, "wallpaper-rendering.html");
            await File.WriteAllTextAsync(fixturePath,
                BuildHeadlessFixture(styles, adjustedTint, RenderTint(WallpaperTransparency.Maximum),
                    RenderTint(WallpaperTransparency.Minimum), reproduceInstalledComposerBlur: true), token);
            var applied = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "composer-applied", token);
            var restored = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "composer-restored", token);

            var beforeComposerPaint = root.GetProperty("beforeComposerPaint");
            var adjustedComposerPaint = root.GetProperty("adjustedComposerPaint");
            var restoredComposerPaint = root.GetProperty("restoredComposerPaint");
            Assert.Multiple(
                () => Assert.Equal("verified", root.GetProperty("adjustedTint").GetString()),
                () => Assert.Equal("color(srgb 1 1 1 / 0.4)", root.GetProperty("adjustedBackground").GetString()),
                () => Assert.Equal("rgba(0, 0, 0, 0)",
                    beforeComposerPaint.GetProperty("backgroundColor").GetString()),
                () => Assert.Equal("none", beforeComposerPaint.GetProperty("backgroundImage").GetString()),
                () => Assert.Equal("blur(12px)", beforeComposerPaint.GetProperty("backdropFilter").GetString()),
                () => Assert.Equal("rgba(0, 0, 0, 0)",
                    adjustedComposerPaint.GetProperty("backgroundColor").GetString()),
                () => Assert.Equal("none", adjustedComposerPaint.GetProperty("backgroundImage").GetString()),
                () => Assert.Equal("none", adjustedComposerPaint.GetProperty("backdropFilter").GetString()),
                () => Assert.Equal("rgba(0, 0, 0, 0)",
                    restoredComposerPaint.GetProperty("backgroundColor").GetString()),
                () => Assert.Equal("none", restoredComposerPaint.GetProperty("backgroundImage").GetString()),
                () => Assert.Equal("blur(12px)", restoredComposerPaint.GetProperty("backdropFilter").GetString()),
                () => Assert.Equal(480, applied.PixelWidth),
                () => Assert.Equal(300, applied.PixelHeight),
                () => AssertComposerPixel(applied, 80, 64, "applied", "light wallpaper", Color.FromRgb(255, 102, 102)),
                () => AssertComposerPixel(applied, 464, 64, "applied", "light wallpaper", Color.FromRgb(102, 102, 255)),
                () => AssertComposerPixel(applied, 84, 88, "applied", "composer backdrop", Colors.Black),
                () => AssertComposerPixel(applied, 92, 88, "applied", "composer backdrop", Colors.White),
                () => Assert.Equal(480, restored.PixelWidth),
                () => Assert.Equal(300, restored.PixelHeight),
                () => AssertComposerPixel(restored, 80, 64, "restored", "light surface", Colors.White),
                () => AssertComposerPixel(restored, 464, 64, "restored", "light surface", Colors.White),
                () => AssertComposerPixel(restored, 84, 88, "restored", "composer backdrop",
                    Color.FromRgb(128, 128, 128)),
                () => AssertComposerPixel(restored, 92, 88, "restored", "composer backdrop",
                    Color.FromRgb(128, 128, 128)));
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Headless Chromium composer checks did not finish within 60 seconds: {executable}");
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM to the Chromium executable to run the headless regression.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_clears_visible_task_summary_layers_and_restores_them()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var executable = Path.GetFullPath(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)
            ?? throw new InvalidOperationException($"{HeadlessBrowserSetting} is not set."));
        Assert.True(File.Exists(executable), $"Chromium executable does not exist: {executable}");

        var styles = await ImportWallpaperStylesAsync(token);
        var adjustedTint = RenderTint(AdjustedTransparency);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-summary-");
        try
        {
            var resultPath = $"/result/{Guid.NewGuid():N}";
            var fixture = BuildHeadlessFixture(styles, adjustedTint, RenderTint(WallpaperTransparency.Maximum),
                RenderTint(WallpaperTransparency.Minimum), resultPath, reproduceInstalledSummary: true);

            HeadlessProcessResult process;
            try
            {
                process = await RunHeadlessChromiumWithResultAsync(executable, profile.FullName, fixture, resultPath,
                    token);
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Headless Chromium did not finish within 60 seconds: {executable}");
            }

            Assert.True(process.ExitCode is null or 0,
                $"Headless Chromium failed.\n{process.StandardError}\n{process.StandardOutput}\n{ReadFailure(process)}");
            Assert.True(process.FixtureState == "complete",
                $"Headless fixture did not reach its completion marker.\n{process.StandardError}\n" +
                $"{process.StandardOutput}\n{ReadFailure(process)}");

            using var result = ReadHeadlessResult(process);
            var root = result.RootElement;
            var before = root.GetProperty("beforeSummaryPaint");
            var adjusted = root.GetProperty("adjustedSummaryPaint");
            var restored = root.GetProperty("restoredSummaryPaint");
            var obstruction = root.GetProperty("summaryObstruction");
            var beforeVisibility = root.GetProperty("beforeSummaryVisibility");
            var adjustedVisibility = root.GetProperty("adjustedSummaryVisibility");
            var restoredVisibility = root.GetProperty("restoredSummaryVisibility");
            const string opaque = "rgb(255, 255, 255)";
            const string transparent = "rgba(0, 0, 0, 0)";
            Assert.Multiple(
                () => Assert.Equal("verified", root.GetProperty("adjustedTint").GetString()),
                () => Assert.Equal("color(srgb 1 1 1 / 0.4)", root.GetProperty("adjustedBackground").GetString()),
                () => Assert.Equal("background-covered", obstruction.GetProperty("obstructed").GetString()),
                () => Assert.Equal("verified", obstruction.GetProperty("cleared").GetString()),
                () => AssertSummaryVisibility(beforeVisibility, "before"),
                () => AssertSummaryVisibility(adjustedVisibility, "adjusted"),
                () => AssertSummaryVisibility(restoredVisibility, "restored"),
                () => AssertSummaryLayer(before.GetProperty("panel"), "before", "panel", opaque),
                () => AssertSummaryLayer(before.GetProperty("directHeader"), "before", "direct header", opaque),
                () => AssertSummaryLayer(before.GetProperty("nestedHeader"), "before", "nested header", opaque),
                () => AssertSummaryLayer(before.GetProperty("directHeaderBefore"), "before",
                    "direct header ::before", opaque, generated: true),
                () => AssertSummaryLayer(before.GetProperty("nestedHeaderBefore"), "before",
                    "nested header ::before", opaque, generated: true),
                () => AssertSummaryLayer(adjusted.GetProperty("panel"), "adjusted", "panel", transparent),
                () => AssertSummaryLayer(adjusted.GetProperty("directHeader"), "adjusted", "direct header",
                    transparent),
                () => AssertSummaryLayer(adjusted.GetProperty("nestedHeader"), "adjusted", "nested header",
                    transparent),
                () => AssertSummaryLayer(adjusted.GetProperty("directHeaderBefore"), "adjusted",
                    "direct header ::before", transparent, generated: true),
                () => AssertSummaryLayer(adjusted.GetProperty("nestedHeaderBefore"), "adjusted",
                    "nested header ::before", transparent, generated: true),
                () => AssertSummaryLayer(restored.GetProperty("panel"), "restored", "panel", opaque),
                () => AssertSummaryLayer(restored.GetProperty("directHeader"), "restored", "direct header", opaque),
                () => AssertSummaryLayer(restored.GetProperty("nestedHeader"), "restored", "nested header", opaque),
                () => AssertSummaryLayer(restored.GetProperty("directHeaderBefore"), "restored",
                    "direct header ::before", opaque, generated: true),
                () => AssertSummaryLayer(restored.GetProperty("nestedHeaderBefore"), "restored",
                    "nested header ::before", opaque, generated: true));
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Headless Chromium summary checks did not finish within 60 seconds: {executable}");
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM to the Chromium executable to run the headless regression.",
        SkipUnless = nameof(HeadlessChromiumRequested))]
    public async Task Headless_chromium_clears_expanded_changes_panes_and_restores_them()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var executable = Path.GetFullPath(Environment.GetEnvironmentVariable(HeadlessBrowserSetting)
            ?? throw new InvalidOperationException($"{HeadlessBrowserSetting} is not set."));
        Assert.True(File.Exists(executable), $"Chromium executable does not exist: {executable}");

        var styles = await ImportWallpaperStylesAsync(token);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-changes-");
        try
        {
            var resultPath = $"/result/{Guid.NewGuid():N}";
            var fixture = BuildChangesHeadlessFixture(styles, RenderTint(AdjustedTransparency), resultPath);
            var process = await RunHeadlessChromiumWithResultAsync(executable, profile.FullName, fixture, resultPath,
                token);
            Assert.True(process.ExitCode is null or 0,
                $"Headless Chromium failed.\n{process.StandardError}\n{process.StandardOutput}\n{ReadFailure(process)}");
            Assert.True(process.FixtureState == "complete",
                $"Headless fixture did not reach its completion marker.\n{ReadFailure(process)}");
            using var result = ReadHeadlessResult(process);
            Assert.Equal("verified", result.RootElement.GetProperty("state").GetString());
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Headless Chromium Changes checks did not finish within 60 seconds: {executable}");
        }
        finally
        {
            await DeleteProfileAsync(profile.FullName);
        }
    }

    private static string BuildChangesHeadlessFixture((string Wallpaper, string Tint) styles, string adjustedTint,
        string resultPath)
    {
        var script = """
            <script>
            (async () => {
                const report = async (state, value) => {
                    const response = await fetch(__RESULT_PATH__, {
                        method: "POST", headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({ state, value })
                    });
                    if (!response.ok) throw new Error("The fixture result endpoint returned " + response.status + ".");
                };
                try {
                    document.body.style.setProperty("--color-surface", "white");
                    const installed = document.createElement("style");
                    installed.textContent = `
                        [data-changes-review] {
                            position: absolute; top: 60px; left: 20px; width: 220px; height: 140px;
                            background: var(--app-shell-panel-background, var(--color-surface));
                        }
                        [data-changes-review] > [data-app-action-review-scroll],
                        [data-changes-review] [class~="group/file-diff"],
                        [data-changes-review] [class~="group/file-diff"] > div[role="presentation"], diffs-container {
                            --codex-diffs-surface: var(--color-surface);
                            background: var(--codex-diffs-surface);
                        }
                        [data-changes-review] > [data-app-action-review-scroll],
                        [data-changes-review] [class~="group/file-diff"] { position: absolute; inset: 0; }
                        [data-changes-review] [class~="group/file-diff"] > div[role="presentation"] {
                            position: absolute; inset: 0 0 auto; height: 20px;
                        }
                        [data-changes-review] diffs-container { position: absolute; inset: 24px 0 0; }
                        [data-changes-unrelated] { position: absolute; top: 170px; left: 260px; width: 120px; height: 80px; }
                    `;
                    document.head.append(installed);

                    const createHost = () => {
                        const host = document.createElement("diffs-container");
                        host.attachShadow({ mode: "open" }).innerHTML = `
                            <style>
                              :host {
                                --diffs-light-bg: rgb(204, 255, 204); --diffs-dark-bg: rgb(255, 204, 204);
                                background-color: var(--codex-diffs-surface);
                              }
                              [data-diffs-header], :is([data-diff], [data-file]) {
                                --codex-diffs-surface: var(--color-surface);
                                --diffs-bg: var(--codex-diffs-surface) !important;
                                background-color: var(--diffs-bg);
                                position: absolute; left: 0; width: 100%; height: 16px;
                              }
                              [data-diffs-header] { top: 0; }
                              [data-diff] { top: 20px; height: 32px; }
                              [data-file] { top: 56px; }
                              [data-diff-gutter], [data-diff-line] {
                                position: absolute; top: 0; width: 20px; height: 16px;
                              }
                              [data-diff-gutter="added"] { left: 0; background-color: var(--diffs-light-bg); }
                              [data-diff-gutter="deleted"] { left: 24px; background-color: var(--diffs-dark-bg); }
                              [data-diff-line][data-selected="true"] { left: 48px; background-color: rgb(0, 0, 255); }
                            </style>
                            <div data-diffs-header></div>
                            <div data-diff>
                              <span data-diff-gutter="added"></span><span data-diff-gutter="deleted"></span>
                              <span data-diff-line data-selected="true"></span>
                            </div>
                            <div data-file></div>`;
                        return host;
                    };
                    const createReview = parent => {
                        const backing = document.createElement("div");
                        backing.className = "bg-[var(--app-shell-panel-background,var(--color-surface))]";
                        backing.setAttribute("data-changes-review", "");
                        const scroll = document.createElement("div");
                        scroll.setAttribute("data-app-action-review-scroll", "");
                        const card = document.createElement("div");
                        card.className = "group/file-diff";
                        const sticky = document.createElement("div");
                        sticky.className = "sticky";
                        sticky.setAttribute("role", "presentation");
                        const host = createHost();
                        card.append(sticky, host);
                        scroll.append(card);
                        backing.append(scroll);
                        parent.append(backing);
                        return { layers: { backing, scroll, card, sticky, host }, host };
                    };
                    const layout = document.querySelector(
                        'main[data-app-shell-main-surface]:not([data-app-shell-active-page="false"]) ' +
                        "[data-app-shell-main-content-layout]");
                    layout.style.position = "relative";
                    const active = createReview(layout);
                    const inactive = createReview(document.querySelector(
                        'main[data-app-shell-active-page="false"]'));
                    const unrelated = createHost();
                    unrelated.setAttribute("data-changes-unrelated", "");
                    layout.append(unrelated);

                    const white = "rgb(255, 255, 255)", clear = "rgba(0, 0, 0, 0)";
                    const expect = (condition, message) => { if (!condition) throw new Error(message); };
                    const expectPaint = (element, color, label) => {
                        const style = getComputedStyle(element);
                        expect(style.backgroundColor === color && style.backgroundImage === "none",
                            label + ": " + style.backgroundColor + ", " + style.backgroundImage);
                    };
                    const expectHost = (host, color, surface, label) => {
                        const style = getComputedStyle(host), shadow = host.shadowRoot;
                        expectPaint(host, color, label + " host");
                        expect(style.getPropertyValue("--color-surface").trim() === surface &&
                            style.getPropertyValue("--codex-diffs-surface").trim() === surface,
                            label + " host surface: " + style.getPropertyValue("--color-surface") + ", " +
                            style.getPropertyValue("--codex-diffs-surface"));
                        for (const selector of ["[data-diffs-header]", "[data-diff]", "[data-file]"]) {
                            const wrapper = getComputedStyle(shadow.querySelector(selector));
                            expect(wrapper.backgroundColor === color && wrapper.backgroundImage === "none" &&
                                wrapper.getPropertyValue("--codex-diffs-surface").trim() === surface &&
                                wrapper.getPropertyValue("--diffs-bg").trim() === surface, label + " " + selector + ": " +
                                wrapper.backgroundColor + ", " + wrapper.getPropertyValue("--diffs-bg"));
                        }
                        expect(style.getPropertyValue("--diffs-light-bg").trim() === "rgb(204, 255, 204)" &&
                            style.getPropertyValue("--diffs-dark-bg").trim() === "rgb(255, 204, 204)",
                            label + " accent defaults changed");
                        for (const [selector, color] of [["[data-diff-gutter=\"added\"]", "rgb(204, 255, 204)"],
                            ["[data-diff-gutter=\"deleted\"]", "rgb(255, 204, 204)"],
                            ["[data-diff-line][data-selected=\"true\"]", "rgb(0, 0, 255)"]])
                            expectPaint(shadow.querySelector(selector), color, label + " " + selector);
                    };
                    const expectReview = (review, color, surface, label) => {
                        for (const [name, element] of Object.entries(review.layers))
                            expectPaint(element, color, label + " " + name);
                        expectHost(review.host, color, surface, label);
                    };
                    const visible = element => {
                        const rect = element.getBoundingClientRect();
                        return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.right > 0 &&
                            rect.top < innerHeight && rect.left < innerWidth &&
                            element.checkVisibility({ visibilityProperty: true, opacityProperty: true });
                    };
                    const expectVisible = label => {
                        const shadow = active.host.shadowRoot;
                        for (const element of [...Object.values(active.layers),
                            ...["[data-diffs-header]", "[data-diff]", "[data-file]", "[data-diff-gutter]",
                                "[data-diff-line]"].map(selector => shadow.querySelector(selector))])
                            expect(visible(element), label + " hidden layer");
                    };
                    const expectOfficial = (color, surface, label) => {
                        expectReview(active, color, surface, label + " active");
                        expectReview(inactive, white, "white", label + " inactive");
                        expectHost(unrelated, white, "white", label + " unrelated");
                        expectVisible(label);
                    };

                    expectOfficial(white, "white", "before");
                    const wallpaper = document.createElement("style"), tint = document.createElement("style");
                    document.head.append(wallpaper, tint);
                    wallpaper.textContent = __WALLPAPER__;
                    tint.textContent = __ADJUSTED_TINT__;
                    const verify = () => (__VERIFY__)(__ADJUSTED_PERCENT__);
                    expect(await verify() === "verified", "applied Changes probe did not verify");
                    const header = active.host.shadowRoot.querySelector("[data-diffs-header]");
                    header.style.setProperty("background-color", "white", "important");
                    expect(await verify() === "background-covered", "shadow header obstruction was not detected");
                    header.style.removeProperty("background-color");
                    expect(await verify() === "verified", "shadow header obstruction did not clear");
                    expectOfficial(clear, "transparent", "applied");
                    wallpaper.textContent = "";
                    tint.textContent = "";
                    expectOfficial(white, "white", "restored");
                    await report("complete", { state: "verified" });
                } catch (error) {
                    try {
                        await report("failed", { error: error instanceof Error ? error.stack ?? error.message : String(error) });
                    } catch (reportError) {
                        console.error("The fixture could not report its failure.", reportError);
                    }
                }
            })();
            </script>
            """;

        script = script
            .Replace("__VERIFY__", WallpaperStyle.VerifyFunction, StringComparison.Ordinal)
            .Replace("__ADJUSTED_PERCENT__", SurfacePercentLiteral(AdjustedTransparency), StringComparison.Ordinal)
            .Replace("__RESULT_PATH__", InlineScriptString(resultPath), StringComparison.Ordinal)
            .Replace("__WALLPAPER__", InlineScriptString(styles.Wallpaper), StringComparison.Ordinal)
            .Replace("__ADJUSTED_TINT__", InlineScriptString(adjustedTint), StringComparison.Ordinal);
        return FixtureHtml.Replace("</html>", script + "</html>", StringComparison.Ordinal)
            .Replace("default-src 'none';", "default-src 'none'; connect-src 'self';", StringComparison.Ordinal);
    }

    private static string BuildHeadlessFixture((string Wallpaper, string Tint) styles, string adjustedTint,
        string transparentTint, string opaqueTint, string? resultPath = null,
        bool reproduceInstalledComposerBlur = false, bool reproduceInstalledSummary = false)
    {
        var script = """
            <script>
            (async () => {
                const resultElement = document.createElement("script");
                resultElement.id = "desktop-manager-wallpaper-result";
                resultElement.type = "application/json";
                document.body.append(resultElement);
                const publish = (state, value) => {
                    resultElement.textContent = JSON.stringify(value).replace(/</g, "\\u003c");
                    document.documentElement.setAttribute("data-desktop-manager-wallpaper-result", state);
                };
                const report = async (state, value) => {
                    publish(state, value);
                    if (__RESULT_PATH__ === null)
                        return;
                    const response = await fetch(__RESULT_PATH__, {
                        method: "POST",
                        headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({ state, value })
                    });
                    if (!response.ok)
                        throw new Error("The fixture result endpoint returned " + response.status + ".");
                };
                document.documentElement.setAttribute("data-desktop-manager-wallpaper-result", "running");
                try {
                    const defaultPercent = __DEFAULT_PERCENT__;
                    const adjustedPercent = __ADJUSTED_PERCENT__;
                    const transparentPercent = __TRANSPARENT_PERCENT__;
                    const opaquePercent = __OPAQUE_PERCENT__;
                    const installedComposerStyle = document.createElement("style");
                    installedComposerStyle.textContent = __INSTALLED_COMPOSER_STYLE__;
                    document.head.append(installedComposerStyle);
                    const installedSummaryStyle = document.createElement("style");
                    installedSummaryStyle.textContent = __INSTALLED_SUMMARY_STYLE__;
                    document.head.append(installedSummaryStyle);
                    const summaryInstalled = installedSummaryStyle.textContent !== "";
                    if (summaryInstalled) {
                        const summaryPanel = document.createElement("div");
                        summaryPanel.setAttribute("data-summary-panel-variant", "summary");
                        summaryPanel.innerHTML =
                            '<header id="direct-summary-header" ' +
                            'class="bg-surface-elevated-secondary before:bg-surface-elevated-secondary"></header>' +
                            '<div><header id="nested-summary-header" ' +
                            'class="bg-surface-elevated-secondary before:bg-surface-elevated-secondary"></header></div>';
                        document.querySelector("[data-app-shell-main-content-layout]").append(summaryPanel);
                    }
                    const surfaceReady = () => (__SURFACE_READY__);
                    const verify = (expectedPercent = defaultPercent) => (__VERIFY__)(expectedPercent);
                    const tint = (expectedPercent = defaultPercent) => (__TINT__)(expectedPercent);
                    const verifyDuringDecode = async update => {
                        const decode = Image.prototype.decode;
                        Image.prototype.decode = function () {
                            update();
                            return decode.call(this);
                        };
                        try {
                            return await verify();
                        } finally {
                            Image.prototype.decode = decode;
                        }
                    };
                    const readChrome = () => {
                        const bar = getComputedStyle(document.querySelector(".h-toolbar-sm"));
                        const header = getComputedStyle(document.querySelector("[data-app-shell-titlebar]"));
                        const menu = document.querySelector("#application-menu-content");
                        const trigger = getComputedStyle(document.querySelector("[role=menubar] button"));
                        const wasHidden = menu.hidden;
                        menu.hidden = false;
                        const menuColor = getComputedStyle(menu).backgroundColor;
                        menu.hidden = wasHidden;
                        return [bar.backgroundColor, bar.borderBottomColor, bar.backdropFilter, bar.boxShadow,
                            header.backgroundColor, menuColor, trigger.backgroundColor];
                    };
                    const readPaint = (selector, pseudo) => {
                        const style = getComputedStyle(document.querySelector(selector), pseudo);
                        return [style.backgroundColor, style.backgroundImage];
                    };
                    const readComposerPaint = () => {
                        const style = getComputedStyle(document.querySelector("[data-composer-layout]"));
                        return {
                            backgroundColor: style.backgroundColor,
                            backgroundImage: style.backgroundImage,
                            backdropFilter: style.backdropFilter
                        };
                    };
                    const readGeneratedPaint = (selector, pseudo) => {
                        const style = getComputedStyle(document.querySelector(selector), pseudo);
                        return [style.content, style.backgroundColor, style.backgroundImage];
                    };
                    const summaryPanelSelector = '[data-summary-panel-variant="summary"]';
                    const summaryHeaderSelector =
                        'header[class~="bg-surface-elevated-secondary"]';
                    const isVisible = element => {
                        const rect = element.getBoundingClientRect();
                        return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.right > 0 &&
                            rect.top < window.innerHeight && rect.left < window.innerWidth &&
                            element.checkVisibility({ visibilityProperty: true, opacityProperty: true });
                    };
                    const readSummaryVisibility = () => summaryInstalled ? {
                        panel: isVisible(document.querySelector(summaryPanelSelector)),
                        directHeader: isVisible(document.querySelector(
                            summaryPanelSelector + " > " + summaryHeaderSelector)),
                        nestedHeader: isVisible(document.querySelector(
                            summaryPanelSelector + " div > " + summaryHeaderSelector))
                    } : null;
                    const readSummaryPaint = () => summaryInstalled ? {
                        panel: readPaint(summaryPanelSelector),
                        directHeader: readPaint(summaryPanelSelector + " > " + summaryHeaderSelector),
                        nestedHeader: readPaint(summaryPanelSelector + " div > " + summaryHeaderSelector),
                        directHeaderBefore: readGeneratedPaint(
                            summaryPanelSelector + " > " + summaryHeaderSelector, "::before"),
                        nestedHeaderBefore: readGeneratedPaint(
                            summaryPanelSelector + " div > " + summaryHeaderSelector, "::before")
                    } : null;
                    const verifySummaryObstruction = async () => {
                        if (!summaryInstalled)
                            return null;
                        const obstruction = document.createElement("style");
                        obstruction.textContent =
                            "#direct-summary-header::before { background: white !important; }";
                        document.head.append(obstruction);
                        const obstructed = await verify(adjustedPercent);
                        obstruction.remove();
                        return { obstructed, cleared: await verify(adjustedPercent) };
                    };
                    const footerSelector = ".thread-scroll-container > div:has(> [data-thread-scroll-footer])";
                    const readStructuralPaint = () => ({
                        settings: readPaint(".settings-surface"),
                        composerLayout: readPaint("[data-composer-layout]"),
                        composerBody: readPaint("[data-composer-body]"),
                        composerUtility: readPaint("[data-composer-utility-rail]"),
                        composerAttachment: readPaint("[data-composer-attachment-pill]"),
                        composerDisclaimer: readPaint(".composer-disclaimer"),
                        footerBefore: readPaint(footerSelector, "::before"),
                        footerAfter: readPaint(footerSelector, "::after"),
                        taskDiff: readPaint("[data-transcript-spacing] > div"),
                        taskDiffRow: readPaint("[data-transcript-spacing] button"),
                        mainContentTopFade: readPaint("[data-app-shell-main-content-top-fade]")
                    });
                    const pixelState = new URLSearchParams(location.search).get("pixel-state");
                    const settle = () => new Promise(resolve =>
                        requestAnimationFrame(() => requestAnimationFrame(resolve)));

                    if (pixelState === "composer-applied" || pixelState === "composer-restored") {
                        // Keep a striped conversation backdrop under the composer so blur and clear pixels differ.
                        const focusArea = document.querySelector('[data-app-shell-focus-area="main"]');
                        const composerLayout = focusArea.querySelector("[data-composer-layout]");
                        const backdropProbe = document.createElement("div");
                        backdropProbe.setAttribute("data-composer-backdrop-probe", "");
                        focusArea.insertBefore(backdropProbe, composerLayout);
                        const layoutStyle = document.createElement("style");
                        layoutStyle.textContent = `
                            [data-app-shell-focus-area="main"] > :not([data-composer-layout],
                                [data-composer-backdrop-probe]) { display: none; }
                            [data-composer-layout], [data-composer-backdrop-probe] {
                                position: absolute; inset: 28px 0 auto; height: 24px;
                            }
                            [data-composer-backdrop-probe] {
                                background: repeating-linear-gradient(90deg, black 0, black 8px,
                                    white 8px, white 16px);
                            }
                        `;
                        const wallpaperStyle = document.createElement("style");
                        const tintStyle = document.createElement("style");
                        document.head.append(layoutStyle, wallpaperStyle, tintStyle);
                        focusArea.hidden = false;
                        wallpaperStyle.textContent = __WALLPAPER__;
                        tintStyle.textContent = __ADJUSTED_TINT__;

                        const adjusted = await verify(adjustedPercent);
                        if (adjusted !== "verified")
                            throw new Error("The applied composer pixel fixture did not verify: " + adjusted);

                        if (pixelState === "composer-restored") {
                            wallpaperStyle.textContent = "";
                            tintStyle.textContent = "";
                        }
                        await settle();
                        await report("complete", { pixelState });
                        return;
                    }

                    if (pixelState === "applied" || pixelState === "applied-dark" || pixelState === "restored") {
                        // Put each surface in its own row so another layer cannot mask its paint.
                        const layoutStyle = document.createElement("style");
                        layoutStyle.textContent = `
                            main > header { background: transparent !important; }
                            [data-app-shell-focus-area="main"] > :is([data-composer-layout],
                                [data-composer-utility-rail], [data-composer-attachment-pill],
                                .alert-surface, .app-shell-content-fade) { display: none; }
                            .settings-surface { inset: 0 0 auto; height: 24px; }
                            [data-composer-body] { inset: 28px 0 auto; height: 24px; }
                            [data-app-shell-main-content-top-fade] { inset: 56px 0 auto; }
                            [data-transcript-spacing] { inset: 84px 0 auto; width: auto; }
                            .thread-scroll-container > div:has(> [data-thread-scroll-footer]) {
                                inset: 112px 0 auto; height: 24px;
                            }
                            .composer-disclaimer { inset: 188px 0 auto; height: 24px; z-index: 3; }
                        `;
                        const wallpaperStyle = document.createElement("style");
                        const tintStyle = document.createElement("style");
                        document.head.append(layoutStyle, wallpaperStyle, tintStyle);
                        document.querySelector('[data-app-shell-focus-area]').hidden = false;
                        document.body.style.setProperty("--color-token-main-surface-primary",
                            pixelState === "applied-dark" ? "black" : "white");
                        wallpaperStyle.textContent = __WALLPAPER__;
                        tintStyle.textContent = __ADJUSTED_TINT__;

                        const adjusted = await verify(adjustedPercent);
                        if (adjusted !== "verified")
                            throw new Error("The applied pixel fixture did not verify: " + adjusted);

                        if (pixelState === "restored") {
                            wallpaperStyle.textContent = "";
                            tintStyle.textContent = "";
                        }
                        await settle();
                        await report("complete", { pixelState });
                        return;
                    }

                    const before = await verify();
                    const beforeChrome = readChrome();
                    const focusArea = document.querySelector("[data-app-shell-focus-area]");
                    focusArea.hidden = false;
                    const beforeStructuralPaint = readStructuralPaint();
                    const beforeComposerPaint = readComposerPaint();
                    const beforeSummaryPaint = readSummaryPaint();
                    const beforeSummaryVisibility = readSummaryVisibility();
                    focusArea.hidden = true;
                    const wallpaperStyle = document.createElement("style");
                    const tintStyle = document.createElement("style");
                    document.head.append(wallpaperStyle, tintStyle);
                    document.body.style.setProperty("--color-token-main-surface-primary", "rgb(255 255 255 / 0.5)");
                    tintStyle.textContent = __DEFAULT_TINT__;
                    const tintWithoutWallpaper = tint();
                    wallpaperStyle.textContent = __WALLPAPER__;

                    const appliedTint = tint();
                    const applied = await verify();
                    const defaultBackground = getComputedStyle(document.body).backgroundColor;
                    const appliedChrome = readChrome();
                    const menu = document.querySelector("#application-menu-content");
                    menu.hidden = false;
                    const openedMenuHidden = menu.hidden;
                    const openedMenuBackground = getComputedStyle(menu).backgroundColor;
                    const openedMenu = await verify();
                    const menuStrip = document.querySelector(".h-toolbar-sm");
                    const menuStripObstructions = {};
                    let obstructedMenuDecodes = 0;
                    for (const [property, value] of Object.entries({
                        background: "white", "border-bottom-color": "white",
                        "box-shadow": "inset 0 -5px white", "backdrop-filter": "blur(8px)"
                    })) {
                        menuStrip.style.setProperty(property, value, "important");
                        menuStripObstructions[property] = await verifyDuringDecode(() => obstructedMenuDecodes++);
                        menuStrip.style.removeProperty(property);
                    }
                    menuStrip.removeAttribute("style");
                    const clearedMenuStrip = await verify();
                    menu.hidden = true;

                    const activeSurface = document.querySelector("main[data-app-shell-main-surface]:not([hidden])");
                    activeSurface.hidden = true;
                    const tintBetweenRoutes = tint();
                    activeSurface.hidden = false;
                    activeSurface.style.visibility = "hidden";
                    const tintWithCssHiddenRoute = tint();
                    activeSurface.style.removeProperty("visibility");
                    activeSurface.style.height = "0";
                    const tintWithCollapsedRoute = tint();
                    activeSurface.style.removeProperty("height");
                    activeSurface.style.transform = "translateX(100vw)";
                    const tintWithOffscreenRoute = tint();
                    activeSurface.style.removeProperty("transform");
                    const tintAfterRouteReturns = tint();

                    const rootStyle = document.documentElement.style;
                    const wallpaperRemovedDuringDecode = await verifyDuringDecode(() =>
                        rootStyle.setProperty("background-image", "none", "important"));
                    rootStyle.removeProperty("background-image");
                    const opaqueTintDuringDecode = await verifyDuringDecode(() =>
                        document.body.style.setProperty("background-color", "white", "important"));
                    document.body.style.removeProperty("background-color");
                    const settings = document.querySelector(".settings-surface");
                    const settingsOpenedDuringDecode = await verifyDuringDecode(() => {
                        focusArea.hidden = false;
                        settings.style.setProperty("background", "white", "important");
                    });
                    settings.removeAttribute("style");
                    const composerBody = document.querySelector("[data-composer-body]");
                    const structuralLayers = { settings, composerBody };
                    const clearLayerGeometryReads = [];
                    for (const [name, element] of Object.entries(structuralLayers)) {
                        for (const method of ["getBoundingClientRect", "checkVisibility"]) {
                            const original = element[method];
                            element[method] = function (...args) {
                                clearLayerGeometryReads.push(`${name}.${method}`);
                                return original.apply(this, args);
                            };
                        }
                    }
                    const expanded = await verify();
                    for (const element of Object.values(structuralLayers)) {
                        delete element.getBoundingClientRect;
                        delete element.checkVisibility;
                    }
                    const appliedStructuralPaint = readStructuralPaint();
                    settings.style.setProperty("background", "white", "important");
                    const obstructed = await verify();
                    settings.style.transform = "translateX(-200vw)";
                    const offscreenOpaqueSettings = await verify();
                    settings.removeAttribute("style");
                    const cleared = await verify();
                    composerBody.style.setProperty("background-color", "white", "important");
                    const obstructedComposer = await verify();
                    composerBody.removeAttribute("style");
                    const composerDisclaimer = document.querySelector(".composer-disclaimer");
                    composerDisclaimer.style.setProperty("background-color", "white", "important");
                    const obstructedComposerDisclaimer = await verify();
                    composerDisclaimer.removeAttribute("style");
                    const clearedComposerDisclaimer = await verify();
                    const footerObstruction = document.createElement("style");
                    footerObstruction.textContent = "#obstructed-footer::before { background: white !important; }";
                    document.querySelector(footerSelector).id = "obstructed-footer";
                    document.head.append(footerObstruction);
                    const obstructedFooter = await verify();
                    footerObstruction.remove();
                    const clearedFooter = await verify();
                    // The idle turn diff row and the leaf main top fade each have their own clear rule.
                    const diffRow = document.querySelector("[data-transcript-spacing] button");
                    diffRow.style.setProperty("background-color", "rgb(255, 0, 0)", "important");
                    const obstructedDiffRow = await verify();
                    diffRow.removeAttribute("style");
                    const clearedDiffRow = await verify();
                    const mainContentTopFade = document.querySelector("[data-app-shell-main-content-top-fade]");
                    mainContentTopFade.style.setProperty("background-image",
                        "linear-gradient(rgb(0, 0, 255), rgb(0, 0, 255))", "important");
                    const obstructedMainContentTopFade = await verify();
                    mainContentTopFade.removeAttribute("style");
                    const clearedMainContentTopFade = await verify();
                    focusArea.hidden = true;

                    // A stale default tint must fail once the adjusted percentage is the expected one.
                    const staleVerify = await verify(adjustedPercent);
                    const staleTint = tint(adjustedPercent);
                    // Rewriting the tint property, so the tint rule paints the same alpha, must not fool either probe.
                    document.body.style.setProperty("--desktop-manager-wallpaper-tint", adjustedPercent + "%");
                    const overriddenTintPropertyVerify = await verify();
                    const overriddenTintPropertyTint = tint();
                    document.body.style.removeProperty("--desktop-manager-wallpaper-tint");

                    tintStyle.textContent = __ADJUSTED_TINT__;
                    const adjustedTint = tint(adjustedPercent);
                    const adjustedBackground = getComputedStyle(document.body).backgroundColor;
                    focusArea.hidden = false;
                    const adjustedComposerPaint = readComposerPaint();
                    focusArea.hidden = true;
                    const summaryObstruction = await verifySummaryObstruction();
                    const adjustedSummaryPaint = readSummaryPaint();
                    const adjustedSummaryVisibility = readSummaryVisibility();
                    document.body.style.setProperty("background-color", "white", "important");
                    const overriddenTint = tint(adjustedPercent);
                    document.body.style.removeProperty("background-color");
                    document.body.style.setProperty("--color-token-main-surface-primary", "rgb(0 0 0 / 0.5)");
                    const darkTint = tint(adjustedPercent);
                    const darkBackground = getComputedStyle(document.body).backgroundColor;
                    document.body.style.setProperty("--color-token-main-surface-primary", "rgb(255 255 255 / 0.5)");
                    tintStyle.textContent = __TRANSPARENT_TINT__;
                    const transparentTint = tint(transparentPercent);
                    const transparent = await verify(transparentPercent);
                    const transparentBackground = getComputedStyle(document.body).backgroundColor;
                    tintStyle.textContent = __OPAQUE_TINT__;
                    const opaqueTint = tint(opaquePercent);
                    const opaque = await verify(opaquePercent);
                    const opaqueBackground = getComputedStyle(document.body).backgroundColor;

                    wallpaperStyle.textContent = "";
                    tintStyle.textContent = "";
                    const restoredSurfaceReady = surfaceReady();
                    const restored = await verify();
                    const restoredChrome = readChrome();
                    focusArea.hidden = false;
                    const restoredStructuralPaint = readStructuralPaint();
                    const restoredComposerPaint = readComposerPaint();
                    const restoredSummaryPaint = readSummaryPaint();
                    const restoredSummaryVisibility = readSummaryVisibility();
                    await report("complete", {
                        surfaceReady: surfaceReady(), before, beforeChrome, tintWithoutWallpaper,
                        appliedTint, applied, tintBetweenRoutes, tintWithCssHiddenRoute, tintWithCollapsedRoute,
                        tintWithOffscreenRoute, tintAfterRouteReturns,
                        defaultBackground, appliedChrome,
                        openedMenuHidden, openedMenuBackground, openedMenu, menuStripObstructions, obstructedMenuDecodes,
                        clearedMenuStrip,
                        wallpaperRemovedDuringDecode, opaqueTintDuringDecode, settingsOpenedDuringDecode,
                        expanded, clearLayerGeometryReads, obstructed, offscreenOpaqueSettings, cleared, obstructedComposer,
                        obstructedComposerDisclaimer, clearedComposerDisclaimer,
                        obstructedFooter, clearedFooter,
                        obstructedDiffRow, clearedDiffRow, obstructedMainContentTopFade, clearedMainContentTopFade,
                        beforeStructuralPaint, appliedStructuralPaint, restoredStructuralPaint,
                        beforeComposerPaint, adjustedComposerPaint, restoredComposerPaint,
                        beforeSummaryPaint, adjustedSummaryPaint, restoredSummaryPaint, summaryObstruction,
                        beforeSummaryVisibility, adjustedSummaryVisibility, restoredSummaryVisibility,
                        staleVerify, staleTint, overriddenTintPropertyVerify, overriddenTintPropertyTint,
                        adjustedTint, adjustedBackground, overriddenTint, darkTint, darkBackground,
                        transparentTint, transparent, transparentBackground, opaqueTint, opaque, opaqueBackground,
                        restoredSurfaceReady, restored, restoredChrome
                    });
                } catch (error) {
                    try {
                        await report("failed", {
                            error: error instanceof Error ? error.stack ?? error.message : String(error)
                        });
                    } catch (reportError) {
                        console.error("The fixture could not report its failure.", reportError);
                    }
                }
            })();
            </script>
            """;

        script = script
            .Replace("__SURFACE_READY__", WallpaperStyle.SurfaceReadyExpression, StringComparison.Ordinal)
            .Replace("__VERIFY__", WallpaperStyle.VerifyFunction, StringComparison.Ordinal)
            .Replace("__TINT__", WallpaperStyle.TintFunction, StringComparison.Ordinal)
            .Replace("__DEFAULT_PERCENT__", SurfacePercentLiteral(WallpaperTransparency.Default), StringComparison.Ordinal)
            .Replace("__ADJUSTED_PERCENT__", SurfacePercentLiteral(AdjustedTransparency), StringComparison.Ordinal)
            .Replace("__TRANSPARENT_PERCENT__", SurfacePercentLiteral(WallpaperTransparency.Maximum), StringComparison.Ordinal)
            .Replace("__OPAQUE_PERCENT__", SurfacePercentLiteral(WallpaperTransparency.Minimum), StringComparison.Ordinal)
            .Replace("__RESULT_PATH__", JsonSerializer.Serialize(resultPath), StringComparison.Ordinal)
            .Replace("__INSTALLED_COMPOSER_STYLE__",
                InlineScriptString(reproduceInstalledComposerBlur ? InstalledComposerStyle : string.Empty),
                StringComparison.Ordinal)
            .Replace("__INSTALLED_SUMMARY_STYLE__",
                InlineScriptString(reproduceInstalledSummary ? InstalledSummaryStyle : string.Empty),
                StringComparison.Ordinal)
            .Replace("__WALLPAPER__", InlineScriptString(styles.Wallpaper), StringComparison.Ordinal)
            .Replace("__DEFAULT_TINT__", InlineScriptString(styles.Tint), StringComparison.Ordinal)
            .Replace("__ADJUSTED_TINT__", InlineScriptString(adjustedTint), StringComparison.Ordinal)
            .Replace("__TRANSPARENT_TINT__", InlineScriptString(transparentTint), StringComparison.Ordinal)
            .Replace("__OPAQUE_TINT__", InlineScriptString(opaqueTint), StringComparison.Ordinal);
        var fixture = FixtureHtml.Replace("</html>", script + "</html>", StringComparison.Ordinal);
        return resultPath is null
            ? fixture
            : fixture.Replace("default-src 'none';", "default-src 'none'; connect-src 'self';",
                StringComparison.Ordinal);
    }

    private static string InlineScriptString(string value) =>
        JsonSerializer.Serialize(value).Replace("</", "<\\/", StringComparison.Ordinal);

    private static string SurfacePercentLiteral(int transparency) =>
        WallpaperTransparency.SurfacePercent(transparency).ToString(CultureInfo.InvariantCulture);

    private static async Task<(string Wallpaper, string Tint)> ImportLargeWallpaperStylesAsync(
        CancellationToken token, ThemePalette? palette = null)
    {
        using var png = CreateLargeWallpaperPng();
        var theme = await new SafeThemeArchiveImporter().ImportWallpaperAsync(png, "Large test wallpaper", token);
        var base64Length = Base64.GetMaxEncodedToUtf8Length(theme.WallpaperBytes.Length);
        Assert.True(base64Length > LargeWallpaperBase64Characters,
            $"The large wallpaper encoded to {base64Length} base64 characters.");
        return (Render(writer => WallpaperStyle.WriteCss(theme.WithPalette(palette), writer, token)),
            RenderTint(WallpaperTransparency.Default));
    }

    internal static MemoryStream CreateLargeWallpaperPng()
    {
        // Seeded noise resists compression, so the PNG keeps the data URL above three million characters.
        var pixels = new byte[LargeWallpaperWidth * LargeWallpaperHeight * 4];
        new Random(20240229).NextBytes(pixels);
        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
            pixels[alpha] = byte.MaxValue;

        var image = BitmapSource.Create(LargeWallpaperWidth, LargeWallpaperHeight, 96, 96, PixelFormats.Bgra32,
            null, pixels, LargeWallpaperWidth * 4);
        image.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var png = new MemoryStream();
        encoder.Save(png);
        png.Position = 0;
        return png;
    }

    private static async Task<HeadlessProcessResult> RunHeadlessScreenshotAsync(string executable, string profile,
        string fixturePath, string pixelState, string screenshotPath, CancellationToken token)
    {
        var startInfo = CreateHeadlessStartInfo(executable, profile);
        startInfo.ArgumentList.Add("--virtual-time-budget=15000");
        startInfo.ArgumentList.Add($"--screenshot={screenshotPath}");
        startInfo.ArgumentList.Add($"{new Uri(fixturePath).AbsoluteUri}?pixel-state={pixelState}");

        using var process = new Process { StartInfo = startInfo };
        token.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException($"Unable to start headless Chromium: {executable}");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token);
            return new HeadlessProcessResult(process.ExitCode, await standardOutput.WaitAsync(token),
                await standardError.WaitAsync(token));
        }
        finally
        {
            await StopHeadlessProcessAsync(process);
        }
    }

    private static async Task<HeadlessProcessResult> RunHeadlessChromiumWithResultAsync(string executable,
        string profile, string fixture, string resultPath, CancellationToken token, bool benchmark = false)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var serverCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var server = ServeHeadlessFixtureAsync(listener, Encoding.UTF8.GetBytes(fixture), resultPath,
            serverCancellation.Token);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var startInfo = CreateHeadlessStartInfo(executable, profile);
        if (benchmark)
        {
            startInfo.ArgumentList.Remove("--window-size=480,300");
            startInfo.ArgumentList.Add("--window-size=1280,800");
            startInfo.ArgumentList.Add("--enable-precise-memory-info");
        }
        startInfo.ArgumentList.Add($"http://127.0.0.1:{port}{FixtureRoute}");

        using var process = new Process { StartInfo = startInfo };
        var processStarted = false;
        Task<string>? standardOutput = null;
        Task<string>? standardError = null;
        HeadlessFixtureResult? fixtureResult = null;
        Exception? serverError = null;
        int? exitCode = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start())
                throw new InvalidOperationException($"Unable to start headless Chromium: {executable}");
            processStarted = true;
            standardOutput = process.StandardOutput.ReadToEndAsync();
            standardError = process.StandardError.ReadToEndAsync();
            var processExit = process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAny(server, processExit).WaitAsync(token);
            if (server.IsCompleted)
            {
                try
                {
                    fixtureResult = await server;
                }
                catch (Exception failure)
                {
                    serverError = failure;
                }
            }

            if (process.HasExited)
                exitCode = process.ExitCode;
        }
        finally
        {
            await serverCancellation.CancelAsync();
            try
            {
                await server;
            }
            catch (Exception) when (serverCancellation.IsCancellationRequested)
            {
            }

            if (processStarted)
                await StopHeadlessProcessAsync(process);
        }

        var output = await standardOutput!.WaitAsync(token);
        var error = await standardError!.WaitAsync(token);
        if (fixtureResult is not null)
            return new HeadlessProcessResult(exitCode, output, error, fixtureResult.State, fixtureResult.Payload);
        if (serverError is not null)
            return new HeadlessProcessResult(exitCode, output, error, "server-error",
                JsonSerializer.Serialize(new { error = serverError.ToString() }));
        return new HeadlessProcessResult(exitCode, output, error);
    }

    private static ProcessStartInfo CreateHeadlessStartInfo(string executable, string profile)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = profile
        };
        foreach (var argument in new[]
                 {
                     "--headless=new",
                     "--disable-gpu",
                     "--disable-background-networking",
                     "--disable-background-timer-throttling",
                     "--disable-backgrounding-occluded-windows",
                     "--disable-component-update",
                     "--disable-default-apps",
                     "--disable-extensions",
                     "--disable-renderer-backgrounding",
                     "--disable-sync",
                     "--force-device-scale-factor=1",
                     "--hide-scrollbars",
                     "--mute-audio",
                     "--no-default-browser-check",
                     "--no-first-run",
                     "--run-all-compositor-stages-before-draw",
                     "--window-size=480,300",
                     $"--user-data-dir={profile}"
                 })
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static async Task<HeadlessFixtureResult> ServeHeadlessFixtureAsync(TcpListener listener, byte[] fixture,
        string resultPath, CancellationToken token)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            using var stream = client.GetStream();
            var request = await ReadHeadlessRequestAsync(stream, token);
            if (request is null)
                continue;
            if (request.Method == "GET" && request.Target == FixtureRoute)
            {
                await WriteHeadlessResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", fixture, token);
                continue;
            }

            if (request.Method == "POST" && request.Target == resultPath)
            {
                using var report = JsonDocument.Parse(request.Body);
                var root = report.RootElement;
                var result = new HeadlessFixtureResult(root.GetProperty("state").GetString(),
                    root.GetProperty("value").GetRawText());
                await WriteHeadlessResponseAsync(stream, 200, "OK", "text/plain", [], token);
                return result;
            }

            await WriteHeadlessResponseAsync(stream, 404, "Not Found", "text/plain",
                Encoding.UTF8.GetBytes("Not found."), token);
        }
    }

    private static async Task<HeadlessHttpRequest?> ReadHeadlessRequestAsync(NetworkStream stream,
        CancellationToken token)
    {
        var header = new List<byte>();
        var next = new byte[1];
        var headerComplete = false;
        while (header.Count < 64 * 1024)
        {
            if (await stream.ReadAsync(next, token) == 0)
            {
                if (header.Count == 0)
                    return null;
                throw new EndOfStreamException("The fixture request headers were incomplete.");
            }
            header.Add(next[0]);
            var count = header.Count;
            if (count >= 4 && header[count - 4] == '\r' && header[count - 3] == '\n'
                && header[count - 2] == '\r' && header[count - 1] == '\n')
            {
                headerComplete = true;
                break;
            }
        }

        if (!headerComplete)
            throw new InvalidDataException("The fixture request headers exceeded 64 KiB.");

        var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var requestLine = lines.FirstOrDefault()?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            ?? throw new InvalidDataException("The fixture request did not contain a request line.");
        if (requestLine.Length < 2)
            throw new InvalidDataException("The fixture request line was incomplete.");
        var contentLength = 0;
        foreach (var line in lines.Skip(1))
        {
            if (!line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                continue;
            contentLength = int.Parse(line["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture);
        }

        if (contentLength is < 0 or > 16 * 1024 * 1024)
            throw new InvalidDataException($"The fixture request body length was invalid: {contentLength}.");
        var body = new byte[contentLength];
        await stream.ReadExactlyAsync(body, token);
        return new HeadlessHttpRequest(requestLine[0], requestLine[1], body);
    }

    private static async Task WriteHeadlessResponseAsync(NetworkStream stream, int statusCode, string reason,
        string contentType, byte[] body, CancellationToken token)
    {
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    private static async Task StopHeadlessProcessAsync(Process process)
    {
        if (process.HasExited)
            return;
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }

        if (!process.HasExited)
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task<BitmapSource> CaptureHeadlessScreenshotAsync(string executable, string profile,
        string fixturePath, string pixelState, CancellationToken token)
    {
        var screenshotPath = Path.Combine(profile, $"wallpaper-{pixelState}.png");
        var process = await RunHeadlessScreenshotAsync(executable, profile, fixturePath, pixelState,
            screenshotPath, token);
        Assert.True(process.ExitCode == 0,
            $"Headless Chromium screenshot failed.\n{process.StandardError}\n{process.StandardOutput}");
        Assert.True(File.Exists(screenshotPath), $"Headless Chromium did not write {screenshotPath}.");
        if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_TEST_METRICS") is { Length: > 0 } results)
        {
            var snapshots = Directory.CreateDirectory(Path.Combine(results, "synthetic-screenshots"));
            File.Copy(screenshotPath, Path.Combine(snapshots.FullName, $"wallpaper-{pixelState}.png"));
        }

        using var stream = File.OpenRead(screenshotPath);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Single(decoder.Frames);
        var screenshot = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        screenshot.Freeze();
        return screenshot;
    }

    private static void AssertSummaryVisibility(JsonElement visibility, string state)
    {
        foreach (var layer in visibility.EnumerateObject())
            Assert.True(layer.Value.GetBoolean(), $"The {state} summary {layer.Name} was not visible.");
    }

    private static void AssertSummaryLayer(JsonElement paint, string state, string surface, string expectedBackground,
        bool generated = false)
    {
        var content = generated ? paint[0].GetString() : null;
        var offset = generated ? 1 : 0;
        var background = paint[offset].GetString();
        var image = paint[offset + 1].GetString();
        Assert.True((!generated || content == "\"\"") && background == expectedBackground && image == "none",
            $"Unexpected {state} {surface} paint: content {content ?? "not generated"}, " +
            $"background {background} (expected {expectedBackground}), image {image}.");
    }

    private static void AssertComposerPixel(BitmapSource screenshot, int x, int y, string state, string surface,
        Color expected)
    {
        var actual = ReadPixel(screenshot, x, y);
        Assert.True(Near(actual, expected),
            $"Unexpected {state} {surface} pixel at ({x},{y}): {actual} (expected {expected}).");
    }

    private static void AssertWallpaperPixels(BitmapSource screenshot, Color expectedLeft,
        Color expectedRight, string state)
    {
        Assert.Equal(480, screenshot.PixelWidth);
        Assert.Equal(300, screenshot.PixelHeight);
        AssertPixel(80, 4, "menu strip", expectedLeft);
        AssertPixel(464, 4, "title bar", expectedRight);

        foreach (var (surface, y) in new[] { ("Settings", 64), ("composer", 88), ("top fade", 108),
                     ("task diff", 144), ("thread footer", 172), ("composer disclaimer", 200) })
        {
            AssertPixel(80, y, surface, expectedLeft);
            AssertPixel(464, y, surface, expectedRight);
        }

        void AssertPixel(int x, int y, string surface, Color expected)
        {
            var actual = ReadPixel(screenshot, x, y);
            Assert.True(Near(actual, expected),
                $"Unexpected {state} {surface} pixel at ({x},{y}): {actual} (expected {expected}).");
        }
    }

    private static JsonDocument ReadHeadlessResult(HeadlessProcessResult process)
    {
        Assert.True(process.ResultPayload is not null, "Headless Chromium did not emit the wallpaper result payload.");
        return JsonDocument.Parse(process.ResultPayload!);
    }

    private static string ReadFailure(HeadlessProcessResult process) =>
        process.ResultPayload is null
            ? "No result payload was emitted."
            : $"Fixture state: {process.FixtureState}\n{process.ResultPayload}";

    private static string[] ReadStrings(JsonElement element) =>
        element.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();

    private static async Task DeleteProfileAsync(string profile)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(profile, recursive: true);
                return;
            }
            catch (Exception error) when (attempt < 4 && error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }

    private sealed record HeadlessFixtureResult(string? State, string Payload);

    private sealed record HeadlessHttpRequest(string Method, string Target, byte[] Body);

    private sealed record HeadlessProcessResult(int? ExitCode, string StandardOutput, string StandardError,
        string? FixtureState = null, string? ResultPayload = null);
}
