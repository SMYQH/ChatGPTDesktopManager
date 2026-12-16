using System.Diagnostics;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Windows.Appearance;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    private const string ScreenshotSetting = "DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS";
    private const string FixtureHtml = """
        <!doctype html>
        <html lang="en" data-codex-window-chrome="application-menu">
        <meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:; script-src 'unsafe-inline'">
        <title>Wallpaper render test</title>
        <style>
          html, body { height: 100%; margin: 0; font: 16px system-ui; }
          main {
            --color-token-main-surface-primary: white;
            background: white;
            height: 100%;
            display: grid;
            grid-template-rows: 48px 1fr;
          }
          main[hidden] { display: none; }
          header { background: #25374a; color: white; padding: 12px 16px; }
          [data-app-shell-titlebar], .h-toolbar-sm { position: absolute; inset: 0 auto auto 0; z-index: 3; }
          .h-toolbar-sm {
            width: 90px; height: 24px; background: var(--codex-titlebar-tint, transparent); border-bottom: 1px solid white;
            backdrop-filter: blur(8px); box-shadow: 0 1px 4px white;
          }
          [data-app-shell-titlebar] { width: 32px; height: 24px; inset-inline-start: auto; inset-inline-end: 0; background: white; }
          [role="menu"] { --color-codex-application-menu: rgb(255 255 255 / 0.5); background: var(--color-codex-application-menu); }
          [role="menuitem"][aria-expanded="true"] { background: rgb(200, 200, 200); }
          section { background-color: white; margin: 12px; border: 1px solid #c5ccd3; display: grid; }
          [data-app-shell-main-content-layout], .messaging-embedded, .thread-pane {
            background: white;
            display: grid;
          }
          [role="main"] { display: grid; grid-template-columns: 1fr 1fr; background: white; }
          .bg-token-main-surface-primary { background: linear-gradient(white, white); }
          .composer { position: absolute; bottom: 20px; left: 45%; width: 10%; height: 30px; background: #dce8dc; }
          .composer-disclaimer { position: absolute; inset: auto 0 0; height: 18px; background: white; }
          [data-app-shell-focus-area="main"] { position: absolute; inset: 48px 0 0; z-index: 2; }
          .settings-surface, [data-composer-layout], [data-composer-body], [data-composer-utility-rail],
          [data-composer-attachment-pill], .alert-surface,
          .app-shell-content-fade { position: absolute; inset: 0; background: white; }
          [data-app-shell-main-content-top-fade] { position: absolute; inset: 0 0 auto; height: 24px; background-image: linear-gradient(white, transparent); }
          .thread-scroll-container > div:has(> [data-thread-scroll-footer]) { position: absolute; inset: auto 0 0; height: 26%; }
          .thread-scroll-container > div::before, .thread-scroll-container > div::after {
            content: ""; position: absolute; inset: 0; pointer-events: none;
          }
          .thread-scroll-container > div::before { background-image: linear-gradient(transparent, white); }
          .thread-scroll-container > div::after { background-color: white; }
          [class~="bg-surface-elevated-secondary/50"], [class~="bg-surface/70"] { background-color: white; }
          [data-transcript-spacing] { position: absolute; bottom: 20%; left: 20%; width: 12%; }
          [data-transcript-spacing] button { border: 0; height: 24px; width: 100%; }
        </style>
        <header data-app-shell-titlebar="true" data-app-shell-application-menu-bar="true"></header>
        <div data-app-shell-frame="true" data-app-shell-application-menu-bar="true" style="--codex-titlebar-tint: white">
          <div class="z-40 h-toolbar-sm">
            <div role="menubar"><button role="menuitem" aria-expanded="true">File</button></div>
          </div>
        </div>
        <div id="application-menu-content" data-radix-menubar-content role="menu" hidden>
          <button role="menuitem">Close</button>
        </div>
        <main data-app-shell-main-surface data-app-shell-active-page="false" hidden></main>
        <main data-app-shell-main-surface>
          <header>Wallpaper render test</header>
          <section data-app-shell-page-surface>
            <div data-app-shell-main-content-layout="thread-edge-scroll">
              <div class="messaging-root messaging-embedded">
                <div class="thread-pane">
                  <div role="main"><div></div><aside class="bg-token-main-surface-primary"></aside></div>
                  <div class="composer"></div>
                  <div class="composer-disclaimer"></div>
                </div>
              </div>
            </div>
          </section>
          <div data-app-shell-focus-area="main" hidden>
            <div data-settings-panel><div class="settings-surface electron:bg-surface"></div></div>
            <div data-composer-layout></div>
            <div data-composer-body></div>
            <div data-composer-utility-rail></div>
            <div data-composer-attachment-pill></div>
            <div class="alert-surface bg-surface"></div>
            <div class="app-shell-content-fade"></div>
            <div data-app-shell-main-content-top-fade></div>
            <div class="thread-scroll-container"><div><div data-thread-scroll-footer></div></div></div>
            <div data-transcript-spacing>
              <div class="bg-surface-elevated-secondary/50">
                <div class="group/turn-diff-header"></div>
                <button class="bg-surface/70" aria-label="Diff row"></button>
              </div>
            </div>
          </div>
        </main>
        </html>
        """;

    public static bool ScreenshotsRequested =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ScreenshotSetting));

    [Fact(Skip = "Set DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS to run the WebView2 visual test.",
        SkipUnless = nameof(ScreenshotsRequested))]
    public async Task Imported_wallpaper_appears_through_the_page_surface_and_can_be_removed()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var screenshots = Directory.CreateDirectory(Environment.GetEnvironmentVariable(ScreenshotSetting)!);

        var desktop = Environment.GetEnvironmentVariable("DESKTOP_MANAGER_PRIVATE_VISUAL") is { Length: > 0 }
            ? new ManagerVisualTests.PrivateDesktop() : null;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                desktop?.Enter();
                using var view = new WebView2();
                var window = new Window
                {
                    Content = view,
                    Width = 480,
                    Height = 300,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    Left = -4096,
                    Top = -4096,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                if (desktop is not null)
                    desktop.VerifyWindow(new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle());
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        var styles = await ImportWallpaperStylesAsync(token);
                        await VerifySnapshotsAsync(view, screenshots.FullName, styles, token);
                        finished.TrySetResult();
                    }
                    catch (Exception error)
                    {
                        finished.TrySetException(error);
                    }
                    finally
                    {
                        window.Close();
                    }
                };
                new System.Windows.Application().Run(window);
                finished.TrySetException(new InvalidOperationException("The fixture closed before capturing screenshots."));
            }
            catch (Exception error)
            {
                finished.TrySetException(error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await finished.Task.WaitAsync(token);
        }
        finally
        {
            if (desktop is not null)
                thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<(string Wallpaper, string Tint)> ImportWallpaperStylesAsync(CancellationToken token,
        ThemePalette? palette = null)
    {
        var theme = await ImportTestWallpaperAsync(token);
        return (Render(writer => WallpaperStyle.WriteCss(theme.WithPalette(palette), writer, token)),
            RenderTint(WallpaperTransparency.Default));
    }

    private static async Task<ValidatedTheme> ImportTestWallpaperAsync(CancellationToken token)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 12, 16));
            context.DrawRectangle(Brushes.Blue, null, new Rect(12, 0, 12, 16));
        }

        var image = new RenderTargetBitmap(24, 16, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var png = new MemoryStream();
        encoder.Save(png);
        png.Position = 0;
        return await new SafeThemeArchiveImporter().ImportWallpaperAsync(png, "Test wallpaper", token);
    }

    private static string RenderTint(int transparency) => Render(writer => WallpaperStyle.WriteTint(transparency, writer));

    private static string Render(Action<Utf8JsonWriter> write)
    {
        using var encoded = new MemoryStream();
        using (var writer = new Utf8JsonWriter(encoded))
            write(writer);
        encoded.Position = 0;
        return JsonSerializer.Deserialize<string>(encoded)
            ?? throw new InvalidDataException("The stylesheet was missing from the renderer payload.");
    }

    private static async Task VerifySnapshotsAsync(WebView2 view, string output, (string Wallpaper, string Tint) styles,
        CancellationToken token)
    {
        var profile = Directory.CreateTempSubdirectory("desktop-manager-wallpaper-");
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initialized = false;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile.FullName).WaitAsync(token);
            environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
            await view.EnsureCoreWebView2Async(environment).WaitAsync(token);
            initialized = true;
            var browser = view.CoreWebView2;
            var loaded = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            browser.NavigationCompleted += (_, args) => loaded.TrySetResult(args);
            browser.NavigateToString(FixtureHtml);
            var navigation = await loaded.Task.WaitAsync(token);
            Assert.True(navigation.IsSuccess, $"Fixture navigation failed: {navigation.WebErrorStatus}");

            await CaptureAsync(browser, output, "01-before.png", Colors.White, Colors.White, token);
            await browser.CallDevToolsProtocolMethodAsync("DOM.enable", "{}").WaitAsync(token);
            await browser.CallDevToolsProtocolMethodAsync("CSS.enable", "{}").WaitAsync(token);
            using var tree = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}").WaitAsync(token));
            var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString()
                ?? throw new InvalidDataException("The fixture did not expose a frame identifier.");
            using var world = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                JsonSerializer.Serialize(new { frameId, worldName = "wallpaper-test" })).WaitAsync(token));
            async Task<string?> ReadWallpaperStatusAsync(string? expression = null)
            {
                var parameters = JsonSerializer.Serialize(new
                {
                    contextId = world.RootElement.GetProperty("executionContextId").GetInt32(),
                    expression = expression ?? WallpaperStyle.VerifyExpression(WallpaperTransparency.Default),
                    awaitPromise = true,
                    returnByValue = true,
                    allowUnsafeEvalBlockedByCSP = false
                });
                using var result = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters)
                    .WaitAsync(token));
                Assert.False(result.RootElement.TryGetProperty("exceptionDetails", out _), result.RootElement.GetRawText());
                return result.RootElement.GetProperty("result").GetProperty("value").GetString();
            }

            Assert.Equal("background-missing", await ReadWallpaperStatusAsync());
            var wallpaperSheet = await CreateStyleSheetAsync(browser, frameId, token);
            var tintSheet = await CreateStyleSheetAsync(browser, frameId, token);
            Assert.NotEqual(wallpaperSheet, tintSheet);
            await WriteStyleSheetAsync(browser, wallpaperSheet, styles.Wallpaper, token);
            await WriteStyleSheetAsync(browser, tintSheet, styles.Tint, token);
            Assert.Equal("verified", await ReadWallpaperStatusAsync());
            await CheckButtonStatesAsync(browser, token);
            var chrome = await browser.ExecuteScriptAsync("""
                (() => {
                    const bar = getComputedStyle(document.querySelector('.h-toolbar-sm'));
                    const header = getComputedStyle(document.querySelector('[data-app-shell-titlebar]'));
                    const menu = document.querySelector('#application-menu-content');
                    const trigger = getComputedStyle(document.querySelector('[role="menubar"] button'));
                    menu.hidden = false;
                    const menuColor = getComputedStyle(menu).backgroundColor;
                    menu.hidden = true;
                    return [bar.backgroundColor, bar.borderBottomColor, bar.backdropFilter, bar.boxShadow,
                        header.backgroundColor, menuColor, trigger.backgroundColor];
                })()
                """).WaitAsync(token);
            Assert.Equal(new[] { "rgba(0, 0, 0, 0)", "rgba(0, 0, 0, 0)", "none", "none",
                    "rgba(0, 0, 0, 0)", "color(srgb 1 1 1 / 0.8)", "rgb(200, 200, 200)" },
                JsonSerializer.Deserialize<string[]>(chrome));
            // Settings, alerts, content fades, composer, and thread footer use different wrappers.
            await browser.ExecuteScriptAsync("document.querySelector('[data-app-shell-focus-area]').removeAttribute('hidden')")
                .WaitAsync(token);
            Assert.Equal("verified", await ReadWallpaperStatusAsync());
            // The default transparency leaves 30% of the red and blue halves of the wallpaper visible.
            await CaptureAsync(browser, output, "02-applied.png",
                Color.FromRgb(255, 179, 179), Color.FromRgb(179, 179, 255), token);
            await browser.ExecuteScriptAsync("""
                document.querySelector('.settings-surface').style.setProperty('background', 'white', 'important')
                """).WaitAsync(token);
            Assert.Equal("background-covered", await ReadWallpaperStatusAsync());
            await browser.ExecuteScriptAsync("document.querySelector('.settings-surface').removeAttribute('style')").WaitAsync(token);
            await browser.ExecuteScriptAsync("document.querySelector('[data-app-shell-focus-area]').setAttribute('hidden', '')")
                .WaitAsync(token);
            await WriteStyleSheetAsync(browser, tintSheet, RenderTint(100), token);
            Assert.Equal("verified", await ReadWallpaperStatusAsync(WallpaperStyle.TintExpression(100)));
            Assert.Equal("verified", await ReadWallpaperStatusAsync(WallpaperStyle.VerifyExpression(100)));
            await CaptureAsync(browser, output, "04-fully-transparent.png", Colors.Red, Colors.Blue, token);
            await WriteStyleSheetAsync(browser, tintSheet, RenderTint(0), token);
            Assert.Equal("verified", await ReadWallpaperStatusAsync(WallpaperStyle.TintExpression(0)));
            await CaptureAsync(browser, output, "05-fully-opaque.png", Colors.White, Colors.White, token);
            await WriteStyleSheetAsync(browser, wallpaperSheet, "", token);
            await WriteStyleSheetAsync(browser, tintSheet, "", token);
            await CaptureAsync(browser, output, "03-restored.png", Colors.White, Colors.White, token);
            await CheckThemeInteractionsAsync(view, output, token);
        }
        finally
        {
            view.Dispose();
            if (initialized)
                await browserExited.Task.WaitAsync(TimeSpan.FromSeconds(8));
            profile.Delete(recursive: true);
        }
    }

    private static async Task CheckButtonStatesAsync(CoreWebView2 browser, CancellationToken token)
    {
        // Force only the private fixture's CSS state. No input is dispatched to Windows.
        await browser.ExecuteScriptAsync("""
            (() => {
                const wrap = document.createElement("div");
                wrap.id = "interactive-test";
                wrap.innerHTML = `
                  <style>
                    #interactive-test button { background: white; color: black; }
                    #interactive-test button:hover { background: rgb(75,85,95); }
                    #interactive-test button:active { background: rgb(38,48,58); }
                    #interactive-test button:focus-visible { background: rgb(100,101,102); outline: solid 2px; }
                  </style>
                  <button id="fixture-pill" data-composer-attachment-pill>File</button>
                  <div data-composer-leading-controls><button id="fixture-tool" class="bg-surface">Tool</button></div>
                  <div data-transcript-spacing><div class="bg-surface-elevated-secondary/50">
                    <div class="group/turn-diff-header"></div>
                    <button id="fixture-changes" class="bg-surface/70">Changes</button>
                  </div></div>`;
                document.querySelector("main:not([hidden])").append(wrap);
            })()
            """).WaitAsync(token);
        try
        {
            using var tree = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{}").WaitAsync(token));
            var root = tree.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
            foreach (var selector in new[] { "#fixture-pill", "#fixture-tool", "#fixture-changes" })
            {
                using var result = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("DOM.querySelector",
                    JsonSerializer.Serialize(new { nodeId = root, selector })).WaitAsync(token));
                var nodeId = result.RootElement.GetProperty("nodeId").GetInt32();
                Assert.True(nodeId > 0);
                async Task<string?> PaintAsync(params string[] forcedPseudoClasses)
                {
                    await browser.CallDevToolsProtocolMethodAsync("CSS.forcePseudoState",
                        JsonSerializer.Serialize(new { nodeId, forcedPseudoClasses })).WaitAsync(token);
                    return JsonSerializer.Deserialize<string>(await browser.ExecuteScriptAsync(
                        $"getComputedStyle(document.querySelector('{selector}')).backgroundColor").WaitAsync(token));
                }
                var idle = await PaintAsync();
                if (selector == "#fixture-changes")
                    Assert.Equal("rgba(0, 0, 0, 0)", idle);
                else
                    Assert.Contains("/ 0.72)", idle, StringComparison.Ordinal);
                Assert.Equal("rgb(75, 85, 95)", await PaintAsync("hover"));
                Assert.Equal("rgb(38, 48, 58)", await PaintAsync("hover", "active"));
                Assert.Equal("rgb(100, 101, 102)", await PaintAsync("focus", "focus-visible"));
                Assert.Equal(idle, await PaintAsync());
            }
        }
        finally
        {
            await browser.ExecuteScriptAsync("document.getElementById('interactive-test')?.remove()").WaitAsync(token);
        }
    }

    private static async Task<string> CreateStyleSheetAsync(CoreWebView2 browser, string frameId,
        CancellationToken token)
    {
        using var created = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("CSS.createStyleSheet",
            JsonSerializer.Serialize(new { frameId, force = true })).WaitAsync(token));
        return created.RootElement.GetProperty("styleSheetId").GetString()
            ?? throw new InvalidDataException("The renderer did not create a stylesheet.");
    }

    private static async Task WriteStyleSheetAsync(CoreWebView2 browser, string styleSheetId, string text,
        CancellationToken token) =>
        await browser.CallDevToolsProtocolMethodAsync("CSS.setStyleSheetText",
            JsonSerializer.Serialize(new { styleSheetId, text })).WaitAsync(token);

    private static async Task CaptureAsync(CoreWebView2 browser, string output, string name,
        Color expectedLeft, Color expectedRight, CancellationToken token)
    {
        using var png = new MemoryStream();
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            png.SetLength(0);
            await browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png).WaitAsync(token);
            png.Position = 0;
            var frame = BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var screenshot = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var header = ReadPixel(screenshot, screenshot.PixelWidth / 2, screenshot.PixelHeight / 12);
            var left = ReadPixel(screenshot, screenshot.PixelWidth / 4, screenshot.PixelHeight * 3 / 4);
            var right = ReadPixel(screenshot, screenshot.PixelWidth * 3 / 4, screenshot.PixelHeight * 3 / 4);
            var composer = ReadPixel(screenshot, screenshot.PixelWidth / 2, screenshot.PixelHeight * 9 / 10);
            var expectedPixels = Near(header, Color.FromRgb(0x25, 0x37, 0x4a))
                && Near(left, expectedLeft) && Near(right, expectedRight)
                && Near(composer, Color.FromRgb(0xdc, 0xe8, 0xdc));
            if (expectedPixels || elapsed.Elapsed >= TimeSpan.FromSeconds(10))
            {
                await File.WriteAllBytesAsync(Path.Combine(output, name), png.ToArray(), token);
                Assert.True(expectedPixels, $"Unexpected pixels in {name}: header {header}, left {left}, right {right}, composer {composer}.");
                return;
            }

            await Task.Delay(50, token);
        }
    }

    private static bool Near(Color actual, Color expected) =>
        Math.Abs(actual.R - expected.R) <= 2 && Math.Abs(actual.G - expected.G) <= 2
        && Math.Abs(actual.B - expected.B) <= 2;

    private static Color ReadPixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, pixel.Length, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }
}
