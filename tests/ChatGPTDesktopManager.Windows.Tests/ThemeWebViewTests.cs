using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Packages;
using ManagerVisualTests;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    // This is the test-owned, in-memory WebView. No events are sent to Windows or any desktop app.
    private static async Task CheckThemeInteractionsAsync(WebView2 view, string output, CancellationToken token)
    {
        var host = Window.GetWindow(view)!;
        host.Width = 1080;
        host.Height = 720;
        var html = (await CompileThemeSurfacesAsync(token)).Replace("__RESULT_PATH__", "null", StringComparison.Ordinal);
        var browser = view.CoreWebView2;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.NavigationCompleted += (_, args) => ready.TrySetResult(args.IsSuccess);
        browser.NavigateToString(html);
        Assert.True(await ready.Task.WaitAsync(token));
        Assert.Equal("about:blank", browser.Source);
        async Task<JsonElement> Evaluate(string script)
        {
            var json = await browser.ExecuteScriptAsync(
                "(() => { try { return {value:(" + script + ")}; } catch(e) { return {error:String(e)}; } })()").WaitAsync(token);
            var result = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.False(result.TryGetProperty("error", out _), json);
            return result.GetProperty("value");
        }

        Task Dispatch(string method, object parameters) =>
            browser.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters)).WaitAsync(token);

        async Task<JsonElement> EvaluatePromiseAsync(string expression)
        {
            var parameters = JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true });
            var json = await browser.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters).WaitAsync(token);
            using var response = JsonDocument.Parse(json);
            Assert.False(response.RootElement.TryGetProperty("exceptionDetails", out _), json);
            return response.RootElement.GetProperty("result").GetProperty("value").Clone();
        }

        async Task<string> FinishAndVerifyAsync(bool keyboard, string palette, bool wallpaper)
        {
            // Run the production probe on the resulting route, including its post-decode checks.
            var expression = $$"""
                (async () => {
                    const button = finish(true, {{(keyboard ? "true" : "false")}});
                    const pack = packs.find(p => p.id === "{{palette}}");
                    const paint = await verify({{(wallpaper ? "70" : "null")}}, pack.expected);
                    check(paint === "verified", button + " " + paint);
                    return button;
                })()
                """;
            return (await EvaluatePromiseAsync(expression)).GetString()!;
        }

        (InstalledPackage Package, InstalledStyles Styles)? local = null;
        if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_INSTALLED_STYLES") == "1")
        {
            new PrivateDesktop().Enter();
            var package = await Task.Run(InstalledPackage.Read, token);
            Assert.SkipWhen(package is null, "No registered ChatGPT package.");
            var styles = await Task.Run(() => InstalledStyles.Read(package), token);
            // NavigateToString is limited to 2 MiB. Pass the verified CSS as a JSON string to textContent.
            // The fixture CSP allows inline styles and data images only. Never navigate to a package URL.
            Assert.True((await Evaluate($"useInstalledStyles({JsonSerializer.Serialize(styles.Css)}," +
                $"{JsonSerializer.Serialize(styles.StickyClass)})")).GetBoolean());
            local = (package, styles);
        }

        Assert.True((await EvaluatePromiseAsync("checkPaintRecovery()")).GetBoolean());
        var plan = ReadStrings(await Evaluate("plan"));
        Assert.Equal(ReadStrings(await Evaluate("buttons.map(b => b.id).sort()")), plan.Distinct().Order(StringComparer.Ordinal));
        var runs = new List<object>();
        var feedback = new List<object>();
        var captures = new List<string>();
        using var dom = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{}").WaitAsync(token));
        var rootId = dom.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
        async Task CheckFeedback(string id, string mode, ThemePalette palette)
        {
            using var response = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("DOM.querySelector",
                JsonSerializer.Serialize(new { nodeId = rootId, selector = "#" + id })).WaitAsync(token));
            var nodeId = response.RootElement.GetProperty("nodeId").GetInt32();
            Assert.True(nodeId > 0);
            var read = $"controlPaint('{id}')";
            var native = $"nativeControlPaint('{id}')";
            var rest = (await Evaluate(read)).GetString();
            Assert.NotEqual((await Evaluate(native)).GetString(), rest);
            try
            {
                foreach (var forcedPseudoClasses in new[] { new[] { "hover" }, ["hover", "active"], ["focus", "focus-visible"] })
                {
                    await Dispatch("CSS.forcePseudoState", new { nodeId, forcedPseudoClasses });
                    var state = (await Evaluate(read)).GetString();
                    Assert.NotEqual(rest, state);
                    Assert.Equal((await Evaluate(native)).GetString(), state);
                    if (forcedPseudoClasses.Contains("focus-visible"))
                        Assert.True((await Evaluate($"parseFloat(getComputedStyle(byId('{id}')).outlineWidth)>0")).GetBoolean());
                }
            }
            finally { await Dispatch("CSS.forcePseudoState", new { nodeId, forcedPseudoClasses = Array.Empty<string>() }); }
            Assert.Equal(rest, (await Evaluate(read)).GetString());
            feedback.Add(new { mode, palette = palette.Id, id });
        }

        foreach (var mode in new[] { "light", "dark" })
        {
            await Evaluate($"reset(), selectTheme('{mode}', {{alone:''}}, null), true");
            var original = await Evaluate("snapshot()");
            await CapturePaletteAsync(browser, output, mode, null, token);
            // A pointer-transparent cover leaves the hit target and computed text color intact.
            // Prove the independent pixel check sees the cover and the label after its removal.
            var labelClip = await Evaluate("labelClip(byId('send'))");
            var fill = mode == "light" ? "white" : "black";
            await Evaluate($"coverSend('::after','{fill}').id='labelCover'");
            Assert.Equal(0, await LabelRangeAsync(browser, labelClip, token));
            await Evaluate("byId('labelCover').remove(), true");
            Assert.True(await LabelRangeAsync(browser, labelClip, token) >= 40, "Send label did not recover.");
            foreach (var palette in ThemePalette.All)
            {
                await Evaluate($"selectTheme('{mode}', packs.find(p=>p.id==='{palette.Id}'), null), inspectPaint(), true");
                await CapturePaletteAsync(browser, output, mode, palette, token);
                await CheckFeedback("send", mode, palette);
                await CheckFeedback("history", mode, palette);
                await Evaluate("byId('preferences').hidden=false, byId('chat').hidden=true, true");
                await CheckFeedback("general", mode, palette);
                await Evaluate("reset(), true");
            }

            foreach (var width in new[] { 1080, 620 })
            {
                host.Width = width;
                await Task.Delay(100, token);
                var viewport = (await Evaluate("innerWidth")).GetInt32();
                Assert.Equal(width < 700, viewport < 700);
                foreach (var palette in ThemePalette.All.Cast<ThemePalette?>().Prepend(null))
                foreach (var wallpaper in palette is null ? new[] { true } : [false, true])
                foreach (var keyboard in new[] { false, true })
                {
                    var id = palette?.Id ?? "native";
                    var image = wallpaper ? "30" : "null";
                    var verifiedButtons = new List<string>(plan.Length);
                    // Exercise every label in all four palettes, split across wide/narrow and pointer/Space.
                    var sampleLabels = (width, keyboard, id, wallpaper) is
                        (1080, false, "tidepool", false) or (1080, true, "native", true) or
                        (620, false, "iris", true) or (620, true, "ember", false);
                    var labels = new List<object>();
                    await Evaluate($"reset(), selectTheme('{mode}', packs.find(p=>p.id==='{id}'), {image}), inspectPaint(), true");
                    for (var index = 0; index < plan.Length; index++)
                    {
                        var key = keyboard ? "true" : "false";
                        var point = await Evaluate($"prepare({index}, {key})");
                        var x = point.GetProperty("x").GetInt32();
                        var y = point.GetProperty("y").GetInt32();
                        if (!keyboard)
                            await Dispatch("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
                        if (sampleLabels)
                        {
                            var range = await LabelRangeAsync(browser, point.GetProperty("clip"), token);
                            Assert.True(range >= 40, $"Covered label {plan[index]} in {mode}/{id}/{width}. Luma range {range}.");
                            labels.Add(new { id = plan[index], range });
                        }
                        if (keyboard)
                        {
                            foreach (var type in new[] { "rawKeyDown", "keyUp" })
                                await Dispatch("Input.dispatchKeyEvent", new { type, key = " ", code = "Space", windowsVirtualKeyCode = 32 });
                        }
                        else
                        {
                            await Dispatch("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", buttons = 1, clickCount = 1 });
                            await Dispatch("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", buttons = 0, clickCount = 1 });
                        }
                        var button = await FinishAndVerifyAsync(keyboard, id, wallpaper);
                        Assert.Equal(plan[index], button);
                        verifiedButtons.Add(button);
                        if (width == 1080 && !keyboard && !wallpaper && palette == ThemePalette.Ember &&
                            plan[index] is "file" or "changes" or "settings" or "manage")
                        {
                            var route = mode + "-" + plan[index];
                            await CapturePaletteAsync(browser, output, route, palette, token);
                            captures.Add(route);
                        }
                    }
                    await Dispatch("Input.dispatchMouseEvent", new { type = "mouseMoved", x = 1, y = 1 });
                    runs.Add(new { mode, palette = id, input = keyboard ? "Space" : "pointer", wallpaper, viewport,
                        buttons = verifiedButtons, paintChecks = verifiedButtons.Count, labels });
                }
            }
            host.Width = 1080;
            await Task.Delay(100, token);
            await Evaluate("reset(), sheet.textContent='', tint.textContent='', true");
            Assert.Equal(original.GetString(), (await Evaluate("snapshot()")).GetString());
        }

        // High contrast must win even when the OS preference changes mid-session.
        await Evaluate("selectTheme('dark',packs[1],30), true");
        await Dispatch("Emulation.setEmulatedMedia", new { features = new[] { new { name = "forced-colors", value = "active" } } });
        Assert.True((await Evaluate("matchMedia('(forced-colors: active)').matches && " +
            "getComputedStyle(root).backgroundImage === 'none' && !getComputedStyle(root).getPropertyValue('--desktop-manager-palette')")).GetBoolean());
        await Dispatch("Emulation.setEmulatedMedia", new { features = Array.Empty<object>() });
        Assert.True((await Evaluate("getComputedStyle(root).backgroundImage.startsWith('url(')")).GetBoolean());
        object? installed = null;
        if (local is { } registration)
        {
            var (package, styles) = registration;
            var startupCases = await CheckInstalledStartupAsync(browser, styles.StartupHtml, token);
            Assert.Equal(package, await Task.Run(InstalledPackage.Read, token));
            installed = new
            {
                family = PackageRelease.OfficialFamily, version = package.Version,
                baseHash = styles.BaseHash, headerHash = styles.HeaderHash, verifiedPaint = true,
                startupHash = styles.StartupHash, startupCases
            };
        }
        await File.WriteAllTextAsync(Path.Combine(output, "theme-input.json"), JsonSerializer.Serialize(new
        {
            scope = "Private WebView2 synthetic content. Chromium pointer and keyboard input, forced colors emulation.",
            forcedColors = true, installed, feedback, captures, runs
        }), token);
    }

    // Clip the synthetic WebView's composited page to the text range. Do not sample the
    // button border, focus ring or the desktop. A flat white or black cover has zero range.
    private static async Task<int> LabelRangeAsync(CoreWebView2 browser, JsonElement clip, CancellationToken token)
    {
        var request = JsonSerializer.Serialize(new { clip, format = "png", captureBeyondViewport = false });
        using var result = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", request)
            .WaitAsync(token));
        using var stream = new MemoryStream(result.RootElement.GetProperty("data").GetBytesFromBase64());
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = image.PixelWidth * 4;
        var pixels = new byte[checked(stride * image.PixelHeight)];
        image.CopyPixels(pixels, stride, 0);
        int low = 255, high = 0;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var value = (19 * pixels[offset] + 183 * pixels[offset + 1] + 54 * pixels[offset + 2]) / 256;
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
        return high - low;
    }

    private static async Task CapturePaletteAsync(CoreWebView2 browser, string output, string mode,
        ThemePalette? palette, CancellationToken token)
    {
        var name = $"{palette?.Id ?? "native"}-{mode}.png";
        await Task.Delay(100, token);
        using var png = new MemoryStream();
        await browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png).WaitAsync(token);
        await File.WriteAllBytesAsync(Path.Combine(output, name), png.ToArray(), token);
        png.Position = 0;
        var frame = BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        Assert.True(image.PixelWidth > 700 && image.PixelHeight > 400, name);
        var corner = ReadPixel(image, 4, 4);
        if (palette is not null)
        {
            static Color Pixel(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var colors = mode.StartsWith("dark", StringComparison.Ordinal) ? palette.Dark : palette.Light;
            Assert.True(Near(corner, Pixel(colors.Glow)), $"Obstructed corner in {name}. Got {corner}.");
            // This point is in the active page's right padding, beyond both gradient stops.
            var page = ReadPixel(image, image.PixelWidth * 97 / 100, image.PixelHeight / 4);
            Assert.True(Near(page, Pixel(colors.Surface)), $"Obstructed route in {name}. Got {page}.");
        }
        else
            Assert.True(mode == "dark" ? corner.R < 70 : corner.R > 235, name);
    }
}
