using System.Globalization;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class WallpaperStyle
{
    private const string ActivePage = """:not([data-app-shell-active-page="false"], [data-app-shell-active-page="false"] *, [hidden], [hidden] *)""";
    internal const string MainSurface = """:is([data-app-shell-main-surface], main.main-surface, main[class*="MainContentSurface"])""" + ActivePage;
    private const string ThreadFooter = """.thread-scroll-container > :has(> [data-thread-scroll-footer])""";
    private const string ComposerSurface = MainSurface + " [data-composer-layout]" + ActivePage;
    private const string TaskSummary = """[data-summary-panel-variant="summary"]""";
    private const string TaskSummaryHeader = TaskSummary + """ header[class~="bg-surface-elevated-secondary"]""";
    private const string TurnDiffCard = """[data-transcript-spacing] [class~="bg-surface-elevated-secondary/50"]:has(> [class~="group/turn-diff-header"])""";
    private const string ReviewScroll = "[data-app-action-review-scroll]";
    private const string ReviewBacking = """div[class~="bg-[var(--app-shell-panel-background,var(--color-surface))]"]:has(""" + ReviewScroll + ActivePage + ")";
    private const string ReviewFile = ReviewScroll + """ [class~="group/file-diff"]""";
    private const string ReviewFileHeader = ReviewFile + """ > div[role="presentation"][class~="sticky"]""";
    private const string ReviewDiffHost = ReviewScroll + " diffs-container";
    private const string ApplicationMenuShell = """:root[data-codex-window-chrome="application-menu"] body:has(""" + MainSurface + ")";
    private const string ApplicationMenuBar = $$"""
        {{ApplicationMenuShell}} [data-app-shell-titlebar][data-app-shell-application-menu-bar="true"],
        {{ApplicationMenuShell}} [data-app-shell-frame][data-app-shell-application-menu-bar="true"] [class~="h-toolbar-sm"]:has(> [role="menubar"])
        """;

    // Route wrappers, the shell backing layer and token-painted panes sit above the shell background.
    private const string BackgroundLayers = $$"""
        body :has({{MainSurface}}),
        body :has({{MainSurface}}) [data-app-shell-surface-backing],
        {{ApplicationMenuBar}},
        {{MainSurface}},
        {{MainSurface}} :is(
            [data-app-shell-page-surface], [data-app-shell-main-content-layout], [role="main"], .thread-scroll-container,
            .messaging-root.messaging-embedded:not([data-floating]),
            .messaging-root.messaging-embedded:not([data-floating]) :is(.thread-pane, .composer-disclaimer),
            [data-app-shell-focus-area] > .bg-surface,
            [data-app-shell-focus-area="main"] > div > .h-full[class~="electron:bg-surface"],
            [data-app-shell-focus-area="main"] [data-settings-panel] > [class~="electron:bg-surface"],
            [class~="bg-surface"],
            [class*="app-shell-content-fade"],
            [data-composer-layout],
            [data-composer-body],
            [data-composer-utility-rail],
            [data-composer-attachment-pill],
            {{ThreadFooter}},
            {{TurnDiffCard}},
            {{TaskSummary}}, {{TaskSummaryHeader}},
            {{ReviewBacking}}, {{ReviewScroll}}, {{ReviewFile}}, {{ReviewFileHeader}}, {{ReviewDiffHost}},
            [data-app-shell-pane-frame], [data-app-shell-pane-frame] .bg-surface,
            :is(div, section, aside).bg-token-main-surface-primary
        ){{ActivePage}},
        {{MainSurface}} {{TurnDiffCard}} button[class~="bg-surface/70"]:not(:hover, :focus-visible){{ActivePage}},
        {{MainSurface}}
            :is(.app-shell-main-content-top-fade, [class*="MainContentTopFade"], [data-app-shell-main-content-top-fade]):not(:has(*))
        """;

    private const string ElementVisibilityCheck = "element.checkVisibility({ visibilityProperty: true, opacityProperty: true })";

    private const string IsVisible = $$"""
        element => {
            const rect = element.getBoundingClientRect();
            return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.right > 0 &&
                rect.top < window.innerHeight && rect.left < window.innerWidth &&
                {{ElementVisibilityCheck}};
        }
        """;

    internal const string SurfaceReadyExpression = $$"""
        [...document.querySelectorAll('{{MainSurface}}')].some({{IsVisible}})
        """;

    // Verify the computed body tint, including a fully transparent tint at 100%.
    private const string TintProbe = """
        const verifyTint = () => {
            const style = getComputedStyle(document.body);
            const tint = style.getPropertyValue("--desktop-manager-wallpaper-tint").trim();
            if (!/^\d{1,3}%$/.test(tint) || style.backgroundImage !== "none")
                return "background-missing";
            const background = style.backgroundColor;
            const relativeColor = /^color\(srgb [^/]+?(?: \/ ([\d.]+))?\)$/.exec(background);
            const alpha = background === "rgba(0, 0, 0, 0)" ? 0 : relativeColor ? Number(relativeColor[1] ?? 1) : NaN;
            if (tint !== `${expectedSurfacePercent}%` || !(Math.abs(alpha - expectedSurfacePercent / 100) < 0.001))
                return "background-covered";
            return "verified";
        };
        """;

    // Verify that the known visible structural layers have cleared after the full stylesheet write.
    private const string StructuralProbe = $$"""
        const structureClear = () => {
            const visible = {{IsVisible}};
            const clear = paint => paint.backgroundImage === "none" && paint.backgroundColor === "rgba(0, 0, 0, 0)";
            // Only a layer that still paints needs a viewport check.
            for (const layer of document.querySelectorAll(`{{BackgroundLayers}}`)) {
                if (!clear(getComputedStyle(layer)) && visible(layer))
                    return false;
            }
            for (const bar of document.querySelectorAll(`{{ApplicationMenuBar}}`)) {
                if (!visible(bar)) continue;
                const paint = getComputedStyle(bar);
                if (paint.boxShadow !== "none" || paint.backdropFilter !== "none" ||
                    (parseFloat(paint.borderBottomWidth) > 0 && paint.borderBottomColor !== "rgba(0, 0, 0, 0)"))
                    return false;
            }
            for (const composer of document.querySelectorAll(`{{ComposerSurface}}`)) {
                if (visible(composer) && getComputedStyle(composer).backdropFilter !== "none")
                    return false;
            }
            for (const footer of document.querySelectorAll(`{{MainSurface}} {{ThreadFooter}}{{ActivePage}}`)) {
                if (visible(footer) && (!clear(getComputedStyle(footer, "::before")) || !clear(getComputedStyle(footer, "::after"))))
                    return false;
            }
            for (const header of document.querySelectorAll(`{{MainSurface}} {{TaskSummaryHeader}}{{ActivePage}}`)) {
                if (visible(header) && !clear(getComputedStyle(header, "::before")))
                    return false;
            }
            for (const host of document.querySelectorAll(`{{MainSurface}} {{ReviewDiffHost}}{{ActivePage}}`)) {
                if (!visible(host) || !host.shadowRoot) continue;
                for (const layer of host.shadowRoot.querySelectorAll("[data-diffs-header], [data-diff], [data-file]")) {
                    if (!clear(getComputedStyle(layer)) && visible(layer))
                        return false;
                }
            }
            return true;
        };
        """;

    internal const string VerifyFunction = $$"""
        (async (expectedSurfacePercent) => {
            const surfaceReady = () => {{SurfaceReadyExpression}};
            if (!surfaceReady()) return "surface-missing";
            {{TintProbe}}
            {{StructuralProbe}}
            const initialTint = verifyTint();
            if (initialTint !== "verified") return initialTint;
            // Route transitions can cover the wallpaper on several consecutive probes. Check paint before reading the image.
            if (!structureClear()) return "background-covered";
            const art = getComputedStyle(document.documentElement).backgroundImage;
            if (!(art.startsWith('url("data:image/png;base64,') || art.startsWith('url("data:image/jpeg;base64,'))
                || !art.endsWith('")'))
                return "background-missing";
            const image = new Image();
            image.src = art.slice(5, -2);
            try {
                await image.decode();
            } catch {
                return "image-unavailable";
            }
            if (!surfaceReady()) return "surface-missing";
            const currentTint = verifyTint();
            if (currentTint !== "verified") return currentTint;
            if (getComputedStyle(document.documentElement).backgroundImage !== art)
                return "background-missing";
            return structureClear() ? "verified" : "background-covered";
        })
        """;

    // A transparency change rewrites only the tint. Check that the root still has a URL image without
    // serializing or decoding it again. The full probe verifies the actual wallpaper when it is applied.
    internal const string TintFunction = $$"""
        ((expectedSurfacePercent) => {
            if (!({{SurfaceReadyExpression}})) return "surface-missing";
            {{TintProbe}}
            const tint = verifyTint();
            if (tint !== "verified") return tint;
            const art = document.documentElement.computedStyleMap().get("background-image");
            if (!(art instanceof CSSImageValue)) return "background-missing";
            return "verified";
        })
        """;

    internal static string VerifyExpression(int transparency) =>
        FormattableString.Invariant($"{VerifyFunction}({WallpaperTransparency.SurfacePercent(transparency)})");

    internal static string TintExpression(int transparency) =>
        FormattableString.Invariant($"{TintFunction}({WallpaperTransparency.SurfacePercent(transparency)})");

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
        // Chromium drops a declaration that mixes var() with a multi-megabyte data URL, so the
        // wallpaper and its tint stay in separate rules on separate elements. The tint lives in its
        // own stylesheet, so changing the transparency never repeats this transfer.
        var prefix = $$"""
            {{theme.Manifest.Css}}
            html:has({{MainSurface}}) {
                background-image: url("data:{{mime}};base64,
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
            {{ApplicationMenuBar}} {
                backdrop-filter: none !important;
                border-bottom-color: transparent !important;
                box-shadow: none !important;
            }
            {{ComposerSurface}} {
                backdrop-filter: none !important;
            }
            {{MainSurface}} {{ReviewDiffHost}}{{ActivePage}} {
                /* The shadow tree derives its wallpaper-facing background from this inherited token. */
                --color-surface: transparent !important;
            }
            {{ApplicationMenuShell}} :is(#application-menu-content[data-radix-menubar-content], [data-radix-menubar-sub-content]) {
                background-color: rgb(from var(--color-codex-application-menu, Canvas) r g b / 80%) !important;
            }
            {{MainSurface}} {{TaskSummaryHeader}}{{ActivePage}}::before,
            {{MainSurface}} {{ThreadFooter}}{{ActivePage}}::before,
            {{MainSurface}} {{ThreadFooter}}{{ActivePage}}::after {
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

    /// <summary>
    /// Writes the single layer between the wallpaper and the interface. The surface colour keeps
    /// (100 - transparency)% so the wallpaper stays visible at the chosen transparency, and every
    /// other pane stays transparent so nothing stacks on top of this layer.
    /// </summary>
    internal static void WriteTint(int transparency, Utf8JsonWriter writer)
    {
        var percent = WallpaperTransparency.SurfacePercent(transparency).ToString(CultureInfo.InvariantCulture);
        // Use the theme's RGB channels and replace its alpha with the slider's surface percentage.
        var color = transparency == WallpaperTransparency.Maximum
            ? "transparent"
            : "rgb(from var(--color-token-main-surface-primary, var(--color-surface, Canvas)) r g b / var(--desktop-manager-wallpaper-tint))";
        writer.WriteStringValue($$"""
            body:has({{MainSurface}}) {
                --desktop-manager-wallpaper-tint: {{percent}}%;
                background-color: {{color}} !important;
                background-image: none !important;
            }
            """);
    }
}
