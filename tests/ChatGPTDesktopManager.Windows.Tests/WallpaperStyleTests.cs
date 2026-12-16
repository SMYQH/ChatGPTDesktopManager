using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WallpaperStyleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepsTheWallpaperOutOfDeclarationsThatUseCustomProperties(bool jpeg)
    {
        var css = await RenderCssAsync(await CreateWallpaperThemeAsync(jpeg));

        // Chromium discards a declaration that mixes var() with a multi-megabyte data URL.
        var image = css.IndexOf("background-image: url(\"data:", StringComparison.Ordinal);
        Assert.True(image >= 0, "The wallpaper must be written as a background image.");
        var end = css.IndexOf(") !important;", image, StringComparison.Ordinal);
        Assert.True(end > image, "The wallpaper declaration must be terminated.");
        var declaration = css[image..(end + ") !important;".Length)];
        Assert.DoesNotContain("var(", declaration, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', declaration);
        Assert.DoesNotContain('\r', declaration);

        Assert.True(css.IndexOf("html:has(", StringComparison.Ordinal) < image,
            "The wallpaper image belongs to the root element.");
        // The tint lives in its own stylesheet, so a transparency change never repeats this transfer.
        const string registration = "@property --desktop-manager-wallpaper-tint";
        Assert.Contains(registration, css, StringComparison.Ordinal);
        Assert.Contains("inherits: false;", css, StringComparison.Ordinal);
        Assert.DoesNotContain("--desktop-manager-wallpaper-tint", css.Replace(registration, "", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.DoesNotContain("backdrop-filter: blur(", css, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WallpaperDoesNotQueryEveryMessageAncestorOrClearArbitraryButtons()
    {
        var css = await RenderCssAsync(await CreateWallpaperThemeAsync(jpeg: false));
        foreach (var rules in new[] { css, WallpaperStyle.VerifyExpression(60) })
        {
            Assert.DoesNotContain("body :has(", rules, StringComparison.Ordinal);
            Assert.DoesNotContain("*:has(", rules, StringComparison.Ordinal);
            // An unqualified footer :has() checks unrelated message descendants during route changes.
            Assert.DoesNotContain(".thread-scroll-container > :has(", rules, StringComparison.Ordinal);
            Assert.Contains("[data-app-shell-frame]", rules, StringComparison.Ordinal);
            Assert.Contains("[data-app-shell-floating-left-panel]", rules, StringComparison.Ordinal);
            Assert.Contains("[data-thread-scroll-footer]", rules, StringComparison.Ordinal);
            Assert.Contains("[data-app-shell-pane-content-viewport]", rules, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("MutationObserver", WallpaperStyle.VerifyFunction, StringComparison.Ordinal);
        Assert.DoesNotContain("@property", RenderTint(60), StringComparison.Ordinal);
        Assert.DoesNotContain(":has(", RenderTint(60), StringComparison.Ordinal);
        Assert.Contains("@container style(--desktop-manager-backdrop: image)", RenderTint(60), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClearsTheShellBackingLayerThatCoversTheMainSurface()
    {
        var css = await RenderCssAsync(await CreateWallpaperThemeAsync(jpeg: false));

        Assert.Contains("[data-app-shell-surface-backing]", css, StringComparison.Ordinal);
        var layers = css.IndexOf("background: transparent !important;", css.IndexOf("[data-app-shell-surface-backing]",
            StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(layers > 0, "The shell backing layer must be cleared with the other structural layers.");
    }

    [Fact]
    public async Task ClearsNestedRouteSurfaces()
    {
        var css = await RenderCssAsync(await CreateWallpaperThemeAsync(jpeg: false));

        Assert.Contains("[data-app-shell-focus-area=\"main\"] [data-settings-panel] > [class~=\"electron:bg-surface\"]",
            css, StringComparison.Ordinal);
        Assert.Contains("[class~=\"bg-surface\"]", css, StringComparison.Ordinal);
        Assert.Contains("[class*=\"app-shell-content-fade\"]", css, StringComparison.Ordinal);
        Assert.Contains("[data-composer-layout]", css, StringComparison.Ordinal);
        Assert.Contains("[data-composer-body]", css, StringComparison.Ordinal);
        Assert.Contains("[data-composer-utility-rail]", css, StringComparison.Ordinal);
        Assert.Contains("[data-composer-attachment-pill]", css, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "100%")]
    [InlineData(30, "70%")]
    [InlineData(100, "0%")]
    public void TheSingleLayerKeepsTheRestOfTheSurface(int transparency, string percent)
    {
        var tint = RenderTint(transparency);

        Assert.Contains($"--desktop-manager-wallpaper-tint: {percent};", tint, StringComparison.Ordinal);
        if (transparency == WallpaperTransparency.Maximum)
            Assert.Contains("background-color: transparent !important;", tint, StringComparison.Ordinal);
        else
            Assert.Contains("var(--desktop-manager-surface, var(--color-token-main-surface-primary, var(--color-surface, Canvas))) r g b / var(--desktop-manager-wallpaper-tint)) !important;",
                tint, StringComparison.Ordinal);
        Assert.Contains("background-image: none !important;", tint, StringComparison.Ordinal);
        // The layer carries no image and no blur, so the wallpaper stays sharp behind it.
        Assert.DoesNotContain("url(", tint, StringComparison.Ordinal);
        Assert.DoesNotContain("backdrop-filter", tint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void TheSingleLayerRejectsATransparencyOutsideTheRange(int transparency) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RenderTint(transparency));

    [Fact]
    public void VerificationReadsTheRootImageAndTheBodyTint()
    {
        var expression = WallpaperStyle.VerifyExpression(60);
        Assert.Contains("getComputedStyle(document.documentElement)", expression, StringComparison.Ordinal);
        Assert.Contains("getComputedStyle(document.body)", expression, StringComparison.Ordinal);
        Assert.Contains("--desktop-manager-wallpaper-tint", expression, StringComparison.Ordinal);
        Assert.Contains("[data-app-shell-surface-backing]", expression, StringComparison.Ordinal);
        Assert.EndsWith(")(40)", expression, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTransparencyProbeDoesNotSerializeOrDecodeTheWallpaperAgain()
    {
        var expression = WallpaperStyle.TintExpression(60);
        Assert.DoesNotContain("new Image()", expression, StringComparison.Ordinal);
        Assert.DoesNotContain("decode()", expression, StringComparison.Ordinal);
        Assert.DoesNotContain("getComputedStyle(document.documentElement)", expression, StringComparison.Ordinal);
        Assert.Contains("--desktop-manager-wallpaper-tint", expression, StringComparison.Ordinal);
        Assert.EndsWith(")(40)", expression, StringComparison.Ordinal);
        Assert.Contains("new Image()", WallpaperStyle.VerifyExpression(60), StringComparison.Ordinal);
    }

    private static async Task<ValidatedTheme> CreateWallpaperThemeAsync(bool jpeg)
    {
        using var image = new InMemoryRandomAccessStream();
        var codec = jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId;
        var encoder = await BitmapEncoder.CreateAsync(codec, image).AsTask(Token);
        var pixels = new byte[64 * 48 * 4];
        new Random(7).NextBytes(pixels);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 64, 48, 96, 96, pixels);
        await encoder.FlushAsync().AsTask(Token);
        image.Seek(0);
        using var source = image.AsStreamForRead();
        return await new SafeThemeArchiveImporter().ImportWallpaperAsync(source, "Wallpaper", Token);
    }

    private static async Task<string> RenderCssAsync(ValidatedTheme theme)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
            WallpaperStyle.WriteCss(theme, writer, Token);
        buffer.Position = 0;
        return await JsonSerializer.DeserializeAsync<string>(buffer, cancellationToken: Token)
            ?? throw new InvalidDataException("The stylesheet was missing from the renderer payload.");
    }

    private static string RenderTint(int transparency)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
            WallpaperStyle.WriteTint(transparency, writer);
        buffer.Position = 0;
        return JsonSerializer.Deserialize<string>(buffer)
            ?? throw new InvalidDataException("The tint was missing from the renderer payload.");
    }
}
