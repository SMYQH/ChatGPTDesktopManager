using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class WallpaperStyle
{
    private const string ActivePage = """:not([data-app-shell-active-page="false"], [data-app-shell-active-page="false"] *, [hidden], [hidden] *)""";
    internal const string MainSurface = """:is([data-app-shell-main-surface], main.main-surface, main[class*="MainContentSurface"])""" + ActivePage;

    // Route wrappers and token-painted panes sit above the shell background.
    private const string BackgroundLayers = $$"""
        body :has({{MainSurface}}),
        {{MainSurface}},
        {{MainSurface}} :is(
            [data-app-shell-page-surface], [data-app-shell-main-content-layout], [role="main"], .thread-scroll-container,
            .messaging-root.messaging-embedded:not([data-floating]),
            .messaging-root.messaging-embedded:not([data-floating]) :is(.thread-pane, .composer-disclaimer),
            [data-app-shell-focus-area] > .bg-surface,
            [data-app-shell-focus-area="main"] > div > .h-full[class~="electron:bg-surface"],
            [data-app-shell-pane-frame], [data-app-shell-pane-frame] .bg-surface,
            :is(div, section, aside).bg-token-main-surface-primary
        ){{ActivePage}}
        """;

    private const string IsVisible = """
        element => {
            const rect = element.getBoundingClientRect();
            return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.right > 0 &&
                rect.top < window.innerHeight && rect.left < window.innerWidth &&
                element.checkVisibility({ visibilityProperty: true, opacityProperty: true });
        }
        """;

    internal const string SurfaceReadyExpression = $$"""
        [...document.querySelectorAll('{{MainSurface}}')].some({{IsVisible}})
        """;

    internal const string VerifyExpression = $$"""
        (async () => {
            if (!({{SurfaceReadyExpression}})) return "surface-missing";
            const style = getComputedStyle(document.body);
            const art = /url\("(data:image\/(?:png|jpeg);base64,[A-Za-z0-9+/=]+)"\)$/.exec(style.backgroundImage);
            if (!art || !style.getPropertyValue("--desktop-manager-wallpaper-tint")) return "background-missing";

            const visible = {{IsVisible}};
            for (const layer of document.querySelectorAll(`{{BackgroundLayers}}`)) {
                if (!visible(layer)) continue;
                const paint = getComputedStyle(layer);
                if (paint.backgroundImage !== "none" || paint.backgroundColor !== "rgba(0, 0, 0, 0)")
                    return "background-covered";
            }

            const image = new Image();
            image.src = art[1];
            try {
                await image.decode();
                return "verified";
            } catch {
                return "image-unavailable";
            }
        })()
        """;

    internal static void WriteCss(ValidatedTheme theme, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        theme.Manifest.Validate();
        var wallpaper = theme.Manifest.Wallpaper;
        if (wallpaper is null || theme.WallpaperBytes.IsEmpty)
        {
            writer.WriteStringValue(theme.Manifest.Css);
            return;
        }

        var mime = wallpaper.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg";
        var prefix = $$"""
            {{theme.Manifest.Css}}
            body:has({{MainSurface}}) {
                --desktop-manager-wallpaper-tint: color-mix(in srgb, var(--color-token-main-surface-primary, var(--color-surface, Canvas)) 78%, transparent);
                background-image: linear-gradient(var(--desktop-manager-wallpaper-tint), var(--desktop-manager-wallpaper-tint)),
                    url("data:{{mime}};base64,
            """;
        const string suffix = $$"""
            ") !important;
                background-position: center !important;
                background-repeat: no-repeat !important;
                background-size: cover !important;
                background-attachment: fixed !important;
            }
            {{BackgroundLayers}} {
                background: transparent !important;
            }
            {{MainSurface}}
                :is(.app-shell-main-content-top-fade, [class*="MainContentTopFade"], [data-app-shell-main-content-top-fade]):not(:has(*)) {
                background: transparent !important;
            }
            """;

        writer.WriteStringValueSegment(prefix.AsSpan(), isFinalSegment: false);
        const int charactersPerBlock = 4 * 1024;
        const int bytesPerBlock = charactersPerBlock / 4 * 3;
        Span<char> encoded = stackalloc char[charactersPerBlock];
        var remaining = theme.WallpaperBytes.Span;
        while (!remaining.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(remaining.Length, bytesPerBlock);
            if (!Convert.TryToBase64Chars(remaining[..length], encoded, out var written))
                throw new InvalidOperationException("Unable to encode the wallpaper.");
            writer.WriteStringValueSegment(encoded[..written], isFinalSegment: false);
            remaining = remaining[length..];
        }
        writer.WriteStringValueSegment(suffix.AsSpan(), isFinalSegment: true);
    }
}
