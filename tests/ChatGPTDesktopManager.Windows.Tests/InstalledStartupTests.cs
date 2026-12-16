using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ManagerVisualTests;
using Microsoft.Web.WebView2.Core;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed partial class WallpaperRenderingTests
{
    // Last navigation of the disposable WebView. Serve one verified document and deny every subresource.
    // The startup page has no active shell. Leftover styles must not paint over the official loader.
    private static async Task<List<string>> CheckInstalledStartupAsync(CoreWebView2 browser, string html,
        CancellationToken token)
    {
        new PrivateDesktop().Enter();
        const string address = "https://startup.manager-test.invalid/";
        browser.Settings.IsScriptEnabled = false;
        browser.Settings.IsWebMessageEnabled = false;
        browser.Settings.AreHostObjectsAllowed = false;
        browser.Settings.AreDefaultScriptDialogsEnabled = false;
        browser.NavigationStarting += (_, args) => args.Cancel = args.Uri != address;
        browser.FrameNavigationStarting += (_, args) => args.Cancel = true;
        browser.NewWindowRequested += (_, args) => args.Handled = true;
        browser.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
        browser.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        browser.DownloadStarting += (_, args) => args.Cancel = true;
        browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        var served = false;
        browser.WebResourceRequested += (_, args) =>
        {
            var environment = browser.Environment;
            if (!served && args.Request.Uri == address && args.Request.Method == "GET" &&
                args.ResourceContext == CoreWebView2WebResourceContext.Document)
            {
                served = true;
                args.Response = environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html), false),
                    200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-DNS-Prefetch-Control: off\r\n" +
                    "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'");
            }
            else
                args.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "Cache-Control: no-store");
        };
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.NavigationCompleted += (_, args) => loaded.TrySetResult(args.IsSuccess);
        browser.Navigate(address);
        Assert.True(await loaded.Task.WaitAsync(token));
        Assert.True(served);
        Assert.Equal(address, browser.Source);

        async Task<JsonElement> Evaluate(string expression)
        {
            var parameters = new { expression, awaitPromise = true, returnByValue = true, allowUnsafeEvalBlockedByCSP = false };
            using var result = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(parameters)).WaitAsync(token));
            Assert.False(result.RootElement.TryGetProperty("exceptionDetails", out _), "Startup check failed.");
            return result.RootElement.GetProperty("result").GetProperty("value").Clone();
        }

        const string paint = """
            [document.documentElement, document.body, document.querySelector('#root'),
             document.querySelector('.startup-loader'), document.querySelector('[data-startup-surface]')].map(element => {
                const style = getComputedStyle(element);
                return [style.backgroundColor, style.backgroundImage, style.color, style.visibility, style.display, style.opacity,
                    getComputedStyle(element, '::after').backgroundImage,
                    style.getPropertyValue('--desktop-manager-backdrop'), style.getPropertyValue('--desktop-manager-palette')];
            })
            """;
        Assert.True((await Evaluate("document.querySelector('.startup-loader').getBoundingClientRect().width > 100")).GetBoolean());
        Assert.False((await Evaluate(WallpaperStyle.SurfaceReadyExpression)).GetBoolean());
        Assert.Equal(0, (await Evaluate("document.querySelectorAll('button,[role=button]').length")).GetInt32());
        using var tree = JsonDocument.Parse(await browser.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}").WaitAsync(token));
        var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString()!;
        var background = await CreateStyleSheetAsync(browser, frameId, token);
        var tint = await CreateStyleSheetAsync(browser, frameId, token);
        Assert.NotEqual(background, tint);
        var cases = new List<string>();
        var logoColors = new HashSet<string>();
        foreach (var mode in new[] { "light", "dark" })
        {
            var features = new[] { new { name = "prefers-color-scheme", value = mode } };
            await browser.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia", JsonSerializer.Serialize(new { features }))
                .WaitAsync(token);
            Assert.True((await Evaluate($"matchMedia('(prefers-color-scheme: {mode})').matches")).GetBoolean());
            var initial = await Evaluate(paint);
            var logo = initial[4];
            Assert.True((await Evaluate("document.querySelector('[data-startup-surface]').getBoundingClientRect().width > 0")).GetBoolean());
            Assert.Equal("visible", logo[3].GetString());
            Assert.Equal("1", logo[5].GetString());
            Assert.NotEqual("rgba(0, 0, 0, 0)", logo[0].GetString());
            Assert.True(logoColors.Add(logo[0].GetString()!), "Startup logo paint did not change with the color scheme.");
            var original = initial.GetRawText();
            foreach (var palette in ThemePalette.All.Cast<ThemePalette?>().Prepend(null))
            foreach (var image in palette is null ? new[] { true } : [false, true])
            {
                var styles = image ? await ImportWallpaperStylesAsync(token, palette) :
                    (Wallpaper: Render(writer => WallpaperStyle.WriteCss(ValidatedTheme.FromPalette(palette!), writer, token)), Tint: "");
                await WriteStyleSheetAsync(browser, background, styles.Wallpaper, token);
                await WriteStyleSheetAsync(browser, tint, styles.Tint, token);
                Assert.Equal(original, (await Evaluate(paint)).GetRawText());
                var verify = WallpaperStyle.VerifyExpression(image ? WallpaperTransparency.Default : null, palette);
                Assert.Equal("surface-missing", (await Evaluate(verify)).GetString());
                await WriteStyleSheetAsync(browser, background, "", token);
                Assert.Equal(original, (await Evaluate(paint)).GetRawText());
                await WriteStyleSheetAsync(browser, tint, "", token);
                Assert.Equal(original, (await Evaluate(paint)).GetRawText());
                cases.Add($"{mode}/{palette?.Id ?? "native"}/{(image ? "image" : "gradient")}");
            }
        }
        Assert.Equal(address, browser.Source);
        return cases;
    }
}
