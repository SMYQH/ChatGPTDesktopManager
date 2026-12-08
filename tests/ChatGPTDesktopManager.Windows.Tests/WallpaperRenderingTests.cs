using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Windows.Appearance;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WallpaperRenderingTests
{
    private const string ScreenshotSetting = "DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS";
    private const string FixtureHtml = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:">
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
          section { background-color: white; margin: 12px; border: 1px solid #c5ccd3; display: grid; }
          [data-app-shell-main-content-layout], .messaging-embedded, .thread-pane {
            background: white;
            display: grid;
          }
          [role="main"] { display: grid; grid-template-columns: 1fr 1fr; background: white; }
          .bg-token-main-surface-primary { background: linear-gradient(white, white); }
          .composer { position: absolute; bottom: 20px; left: 45%; width: 10%; height: 30px; background: #dce8dc; }
        </style>
        <main data-app-shell-main-surface data-app-shell-active-page="false" hidden></main>
        <main data-app-shell-main-surface>
          <header>Wallpaper render test</header>
          <section data-app-shell-page-surface>
            <div data-app-shell-main-content-layout="thread-edge-scroll">
              <div class="messaging-root messaging-embedded">
                <div class="thread-pane">
                  <div role="main"><div></div><aside class="bg-token-main-surface-primary"></aside></div>
                  <div class="composer"></div>
                </div>
              </div>
            </div>
          </section>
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
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var screenshots = Directory.CreateDirectory(Environment.GetEnvironmentVariable(ScreenshotSetting)!);

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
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
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        var css = await ImportWallpaperCssAsync(token);
                        await VerifySnapshotsAsync(view, screenshots.FullName, css, token);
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
        await finished.Task.WaitAsync(token);
    }

    private static async Task<string> ImportWallpaperCssAsync(CancellationToken token)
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
        var theme = await new SafeThemeArchiveImporter().ImportWallpaperAsync(png, "Test wallpaper", token);
        using var encoded = new MemoryStream();
        using (var writer = new Utf8JsonWriter(encoded))
            WallpaperStyle.WriteCss(theme, writer, token);
        encoded.Position = 0;
        return JsonSerializer.Deserialize<string>(encoded)
            ?? throw new InvalidDataException("The stylesheet was missing from the renderer payload.");
    }

    private static async Task VerifySnapshotsAsync(WebView2 view, string output, string css, CancellationToken token)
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
            var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            using var world = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                JsonSerializer.Serialize(new { frameId, worldName = "wallpaper-test" })).WaitAsync(token));
            var parameters = JsonSerializer.Serialize(new
            {
                contextId = world.RootElement.GetProperty("executionContextId").GetInt32(),
                expression = WallpaperStyle.VerifyExpression,
                awaitPromise = true,
                returnByValue = true,
                allowUnsafeEvalBlockedByCSP = false
            });
            async Task<string?> ReadWallpaperStatusAsync()
            {
                using var result = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters)
                    .WaitAsync(token));
                Assert.False(result.RootElement.TryGetProperty("exceptionDetails", out _), result.RootElement.GetRawText());
                return result.RootElement.GetProperty("result").GetProperty("value").GetString();
            }

            Assert.Equal("background-missing", await ReadWallpaperStatusAsync());
            using var created = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("CSS.createStyleSheet",
                JsonSerializer.Serialize(new { frameId })).WaitAsync(token));
            var styleSheetId = created.RootElement.GetProperty("styleSheetId").GetString();
            await browser.CallDevToolsProtocolMethodAsync("CSS.setStyleSheetText",
                JsonSerializer.Serialize(new { styleSheetId, text = css })).WaitAsync(token);
            Assert.Equal("verified", await ReadWallpaperStatusAsync());
            // A 78% white tint over the red and blue halves of the wallpaper.
            await CaptureAsync(browser, output, "02-applied.png",
                Color.FromRgb(255, 199, 199), Color.FromRgb(199, 199, 255), token);
            await browser.ExecuteScriptAsync("""
                document.querySelector('.thread-pane').style.setProperty('background', 'white', 'important')
                """).WaitAsync(token);
            Assert.Equal("background-covered", await ReadWallpaperStatusAsync());
            await browser.ExecuteScriptAsync("document.querySelector('.thread-pane').removeAttribute('style')").WaitAsync(token);
            await browser.CallDevToolsProtocolMethodAsync("CSS.setStyleSheetText",
                JsonSerializer.Serialize(new { styleSheetId, text = "" })).WaitAsync(token);
            await CaptureAsync(browser, output, "03-restored.png", Colors.White, Colors.White, token);
        }
        finally
        {
            view.Dispose();
            if (initialized)
                await browserExited.Task.WaitAsync(TimeSpan.FromSeconds(8));
            profile.Delete(recursive: true);
        }
    }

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
            if (expectedPixels || elapsed.Elapsed >= TimeSpan.FromSeconds(4))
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
