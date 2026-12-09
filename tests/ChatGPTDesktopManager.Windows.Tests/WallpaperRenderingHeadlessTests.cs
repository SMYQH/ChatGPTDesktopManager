using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    private const string HeadlessBrowserSetting = "DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM";
    private const string CompletionAttribute = "data-desktop-manager-wallpaper-result=\"complete\"";
    private const string ResultElementId = "desktop-manager-wallpaper-result";
    private const int AdjustedTransparency = 60;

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

        var styles = await ImportWallpaperStylesAsync(token);
        var adjustedTint = RenderTint(AdjustedTransparency);
        var transparentTint = RenderTint(WallpaperTransparency.Maximum);
        var opaqueTint = RenderTint(WallpaperTransparency.Minimum);
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-headless-");
        try
        {
            var fixturePath = Path.Combine(profile.FullName, "wallpaper-rendering.html");
            await File.WriteAllTextAsync(fixturePath,
                BuildHeadlessFixture(styles, adjustedTint, transparentTint, opaqueTint), token);

            HeadlessProcessResult process;
            try
            {
                process = await RunHeadlessChromiumAsync(executable, profile.FullName, fixturePath, token);
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Headless Chromium did not finish within 60 seconds: {executable}");
            }

            Assert.True(process.ExitCode == 0,
                $"Headless Chromium failed.\n{process.StandardError}\n{ReadFailure(process.StandardOutput)}");
            Assert.True(process.StandardOutput.Contains(CompletionAttribute, StringComparison.Ordinal),
                $"Headless fixture did not reach its completion marker.\n{process.StandardError}\n{ReadFailure(process.StandardOutput)}");

            using var result = ReadHeadlessResult(process.StandardOutput);
            var root = result.RootElement;
            Assert.True(root.GetProperty("surfaceReady").GetBoolean());
            Assert.Equal("background-missing", root.GetProperty("before").GetString());
            Assert.Equal("background-missing", root.GetProperty("tintWithoutWallpaper").GetString());
            Assert.Equal("verified", root.GetProperty("appliedTint").GetString());
            Assert.Equal("verified", root.GetProperty("applied").GetString());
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
            Assert.Equal("verified", root.GetProperty("clearedMenuStrip").GetString());
            Assert.Equal("verified", root.GetProperty("expanded").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructed").GetString());
            Assert.Equal("verified", root.GetProperty("cleared").GetString());
            Assert.Equal("background-covered", root.GetProperty("obstructedComposer").GetString());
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
    public async Task Headless_chromium_screenshot_composites_wallpaper_under_the_windows_chrome()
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
            AssertChromeStripPixels(applied, Color.FromRgb(255, 102, 102), Color.FromRgb(102, 102, 255),
                "applied");

            var baseline = await CaptureHeadlessScreenshotAsync(executable, profile.FullName, fixturePath,
                "baseline", token);
            AssertChromeStripPixels(baseline, Colors.White, Colors.White, "baseline");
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

    private static string BuildHeadlessFixture((string Wallpaper, string Tint) styles, string adjustedTint,
        string transparentTint, string opaqueTint)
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
                document.documentElement.setAttribute("data-desktop-manager-wallpaper-result", "running");
                try {
                    const defaultPercent = __DEFAULT_PERCENT__;
                    const adjustedPercent = __ADJUSTED_PERCENT__;
                    const transparentPercent = __TRANSPARENT_PERCENT__;
                    const opaquePercent = __OPAQUE_PERCENT__;
                    const surfaceReady = () => (__SURFACE_READY__);
                    const verify = (expectedPercent = defaultPercent) => (__VERIFY__)(expectedPercent);
                    const tint = (expectedPercent = defaultPercent) => (__TINT__)(expectedPercent);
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
                    const footerSelector = ".thread-scroll-container > div:has(> [data-thread-scroll-footer])";
                    const readStructuralPaint = () => ({
                        settings: readPaint(".settings-surface"),
                        composerLayout: readPaint("[data-composer-layout]"),
                        composerBody: readPaint("[data-composer-body]"),
                        composerUtility: readPaint("[data-composer-utility-rail]"),
                        composerAttachment: readPaint("[data-composer-attachment-pill]"),
                        footerBefore: readPaint(footerSelector, "::before"),
                        footerAfter: readPaint(footerSelector, "::after"),
                        taskDiff: readPaint("[data-transcript-spacing] > div"),
                        taskDiffRow: readPaint("[data-transcript-spacing] button"),
                        mainContentTopFade: readPaint("[data-app-shell-main-content-top-fade]")
                    });
                    const pixelState = new URLSearchParams(location.search).get("pixel-state");
                    const settle = () => new Promise(resolve =>
                        requestAnimationFrame(() => requestAnimationFrame(resolve)));

                    const makePixelFixtureTransparent = () => {
                        const headerStyle = document.createElement("style");
                        headerStyle.textContent = "main > header { background: transparent !important; }";
                        document.head.append(headerStyle);
                    };

                    if (pixelState === "baseline") {
                        makePixelFixtureTransparent();
                        const wallpaperStyle = document.createElement("style");
                        const tintStyle = document.createElement("style");
                        document.head.append(wallpaperStyle, tintStyle);
                        wallpaperStyle.textContent = __WALLPAPER__;
                        tintStyle.textContent = __ADJUSTED_TINT__;
                        wallpaperStyle.textContent = "";
                        tintStyle.textContent = "";
                        wallpaperStyle.remove();
                        tintStyle.remove();
                        await settle();
                        publish("complete", { pixelState });
                        return;
                    }

                    const before = await verify();
                    const beforeChrome = readChrome();
                    const focusArea = document.querySelector("[data-app-shell-focus-area]");
                    focusArea.hidden = false;
                    const beforeStructuralPaint = readStructuralPaint();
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
                    if (pixelState === "applied") {
                        makePixelFixtureTransparent();
                        tintStyle.textContent = __ADJUSTED_TINT__;
                        const adjusted = await verify(adjustedPercent);
                        if (adjusted !== "verified")
                            throw new Error("The applied pixel fixture did not verify: " + adjusted);
                        await settle();
                        publish("complete", { pixelState, adjusted });
                        return;
                    }
                    const menu = document.querySelector("#application-menu-content");
                    menu.hidden = false;
                    const openedMenuHidden = menu.hidden;
                    const openedMenuBackground = getComputedStyle(menu).backgroundColor;
                    const openedMenu = await verify();
                    const menuStrip = document.querySelector(".h-toolbar-sm");
                    const menuStripObstructions = {};
                    for (const [property, value] of Object.entries({
                        background: "white", "border-bottom-color": "white",
                        "box-shadow": "inset 0 -5px white", "backdrop-filter": "blur(8px)"
                    })) {
                        menuStrip.style.setProperty(property, value, "important");
                        menuStripObstructions[property] = await verify();
                        menuStrip.style.removeProperty(property);
                    }
                    menuStrip.removeAttribute("style");
                    const clearedMenuStrip = await verify();
                    menu.hidden = true;

                    focusArea.hidden = false;
                    const expanded = await verify();
                    const appliedStructuralPaint = readStructuralPaint();
                    const settings = document.querySelector(".settings-surface");
                    settings.style.setProperty("background", "white", "important");
                    const obstructed = await verify();
                    settings.removeAttribute("style");
                    const cleared = await verify();
                    const composerBody = document.querySelector("[data-composer-body]");
                    composerBody.style.setProperty("background-color", "white", "important");
                    const obstructedComposer = await verify();
                    composerBody.removeAttribute("style");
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
                    publish("complete", {
                        surfaceReady: surfaceReady(), before, beforeChrome, tintWithoutWallpaper,
                        appliedTint, applied, defaultBackground, appliedChrome,
                        openedMenuHidden, openedMenuBackground, openedMenu, menuStripObstructions, clearedMenuStrip,
                        expanded, obstructed, cleared, obstructedComposer, obstructedFooter, clearedFooter,
                        obstructedDiffRow, clearedDiffRow, obstructedMainContentTopFade, clearedMainContentTopFade,
                        beforeStructuralPaint, appliedStructuralPaint, restoredStructuralPaint,
                        staleVerify, staleTint, overriddenTintPropertyVerify, overriddenTintPropertyTint,
                        adjustedTint, adjustedBackground, overriddenTint, darkTint, darkBackground,
                        transparentTint, transparent, transparentBackground, opaqueTint, opaque, opaqueBackground,
                        restoredSurfaceReady, restored, restoredChrome
                    });
                } catch (error) {
                    publish("failed", {
                        error: error instanceof Error ? error.stack ?? error.message : String(error)
                    });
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
            .Replace("__WALLPAPER__", InlineScriptString(styles.Wallpaper), StringComparison.Ordinal)
            .Replace("__DEFAULT_TINT__", InlineScriptString(styles.Tint), StringComparison.Ordinal)
            .Replace("__ADJUSTED_TINT__", InlineScriptString(adjustedTint), StringComparison.Ordinal)
            .Replace("__TRANSPARENT_TINT__", InlineScriptString(transparentTint), StringComparison.Ordinal)
            .Replace("__OPAQUE_TINT__", InlineScriptString(opaqueTint), StringComparison.Ordinal);
        return FixtureHtml.Replace("</html>", script + "</html>", StringComparison.Ordinal);
    }

    private static string InlineScriptString(string value) =>
        JsonSerializer.Serialize(value).Replace("</", "<\\/", StringComparison.Ordinal);

    private static string SurfacePercentLiteral(int transparency) =>
        WallpaperTransparency.SurfacePercent(transparency).ToString(CultureInfo.InvariantCulture);

    private static async Task<HeadlessProcessResult> RunHeadlessChromiumAsync(string executable, string profile,
        string fixturePath, CancellationToken token, string? pixelState = null, string? screenshotPath = null)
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
                     $"--user-data-dir={profile}",
                     "--virtual-time-budget=15000"
                 })
            startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add(screenshotPath is null ? "--dump-dom" : $"--screenshot={screenshotPath}");
        startInfo.ArgumentList.Add(new Uri(fixturePath).AbsoluteUri
            + (pixelState is null ? string.Empty : $"?pixel-state={pixelState}"));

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
            if (!process.HasExited)
            {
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
        }
    }

    private static async Task<BitmapSource> CaptureHeadlessScreenshotAsync(string executable, string profile,
        string fixturePath, string pixelState, CancellationToken token)
    {
        var screenshotPath = Path.Combine(profile, $"wallpaper-{pixelState}.png");
        var process = await RunHeadlessChromiumAsync(executable, profile, fixturePath, token, pixelState,
            screenshotPath);
        Assert.True(process.ExitCode == 0,
            $"Headless Chromium screenshot failed.\n{process.StandardError}\n{process.StandardOutput}");
        Assert.True(File.Exists(screenshotPath), $"Headless Chromium did not write {screenshotPath}.");

        using var stream = File.OpenRead(screenshotPath);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Single(decoder.Frames);
        var screenshot = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        screenshot.Freeze();
        return screenshot;
    }

    private static void AssertChromeStripPixels(BitmapSource screenshot, Color expectedMenuStrip,
        Color expectedTitleBar, string state)
    {
        Assert.Equal(480, screenshot.PixelWidth);
        Assert.Equal(300, screenshot.PixelHeight);
        var menuStrip = ReadPixel(screenshot, 80, 4);
        var titleBar = ReadPixel(screenshot, screenshot.PixelWidth - 16, 4);
        Assert.True(Near(menuStrip, expectedMenuStrip) && Near(titleBar, expectedTitleBar),
            $"Unexpected {state} Windows chrome pixels: menu strip {menuStrip} (expected {expectedMenuStrip}), " +
            $"title bar {titleBar} (expected {expectedTitleBar}).");
    }

    private static JsonDocument ReadHeadlessResult(string output)
    {
        var match = Regex.Match(output,
            $"""<script\b[^>]*\bid="{ResultElementId}"[^>]*>(.*?)</script>""", RegexOptions.Singleline);
        Assert.True(match.Success, "Headless Chromium did not emit the wallpaper result payload.");
        return JsonDocument.Parse(match.Groups[1].Value);
    }

    private static string ReadFailure(string output)
    {
        var match = Regex.Match(output,
            $"""<script\b[^>]*\bid="{ResultElementId}"[^>]*>(.*?)</script>""", RegexOptions.Singleline);
        return match.Success ? match.Groups[1].Value : "No result payload was emitted.";
    }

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

    private sealed record HeadlessProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
