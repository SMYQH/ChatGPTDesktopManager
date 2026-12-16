using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static partial class WallpaperStyle
{
    private const string ActivePage = """:not([data-app-shell-active-page="false"], [data-app-shell-active-page="false"] *, [hidden], [hidden] *)""";
    private const string ShellMain = "[data-app-shell-main-surface]";
    private const string ClassMain = "main.main-surface";
    private const string LegacyMain = """main[class*="MainContentSurface"]""";
    // Descendant selectors already exclude inactive ancestors at the target. Check that chain once.
    private const string SurfaceAncestor = ":is(" + ShellMain + ", " + ClassMain + ", " + LegacyMain + ")";
    // In :has(), try the current shell attribute first. Only check fallback classes when it misses.
    internal const string MainSurface = ShellMain + ActivePage + ", " + ClassMain + ActivePage + ", " + LegacyMain + ActivePage;
    // The shell can outlive the active page during navigation and sign-out.
    private const string ActiveShell = "body:has(" + MainSurface + ")";
    private const string ComposerLayout = SurfaceAncestor + " [data-composer-layout]" + ActivePage;
    private const string NestedComposer = """[class*="ComposerSurface-"]""" + ActivePage;
    private const string ComposerSurface = ComposerLayout + ", " + SurfaceAncestor + " [data-composer-layout] " + NestedComposer;
    private const string Messaging = ".messaging-root.messaging-embedded:not([data-floating])";
    private const string ComposerWrap = SurfaceAncestor + " " + Messaging + " .composer-wrap:not([data-has-composer-surface])" + ActivePage;
    private const string TaskSummary = """:is([data-summary-panel-variant="summary"], [data-summary-panel-variant="panel"])""";
    private const string TaskSummaryHeader = TaskSummary +
        """ header:is([class~="bg-surface-elevated-secondary"], [class~="before:bg-[var(--app-shell-panel-background,var(--color-surface))]"])""";
    private const string TurnDiffCard = """[data-transcript-spacing] [class~="bg-surface-elevated-secondary/50"]:has(> [class~="group/turn-diff-header"])""";
    private const string ReviewScroll = "[data-app-action-review-scroll]";
    private const string ReviewBacking = """div[class~="bg-[var(--app-shell-panel-background,var(--color-surface))]"]:has(""" + ReviewScroll + ActivePage + ")";
    private const string ReviewFile = ReviewScroll + """ [class~="group/file-diff"]""";
    private const string ReviewFileHeader = ReviewFile + """ > div[role="presentation"][class~="sticky"]""";
    private const string ReviewDiffHost = ReviewScroll + " diffs-container";
    private const string NotFloating = ":not([data-app-shell-floating-left-panel], [data-app-shell-floating-left-panel] *)";
    private const string DockedSidebar = "[data-app-shell-frame] .app-shell-left-panel" + NotFloating + ActivePage;
    // Settings also uses surface classes on alerts, menus and action buttons.
    private const string SettingsOverlay = """:is(dialog, .settings-dialog-content, [aria-modal="true"], [role="dialog"], [role="alertdialog"], [role="menu"], [role="alert"], [role="tooltip"])""";
    private const string OutsideSettingsOverlay = ":not(" + SettingsOverlay + ", " + SettingsOverlay + " *)";
    private const string SettingsSurface = """:is(div, section, form):not([aria-modal], [role]:not([role="tabpanel"], [role="presentation"], [role="none"]))""" +
        OutsideSettingsOverlay;
    private const string Idle = """
        :not(:hover, :active, :focus-visible, :disabled, [aria-disabled="true"], [aria-busy="true"],
            [aria-expanded="true"], [aria-pressed="true"], [aria-pressed="mixed"], [aria-selected="true"],
            [aria-checked="true"], [aria-checked="mixed"], [aria-current]:not([aria-current="false"]),
            [data-state="open"], [data-state="checked"], [data-state="indeterminate"], [data-state="on"], [data-loading="true"])
        """;
    private const string StickyHeader = SurfaceAncestor +
        """ div.sticky.z-30.bg-surface[class~="after:from-surface"][class~="after:bg-linear-to-b"]""" + OutsideSettingsOverlay + ActivePage;
    // The page header paints its backing on a generated layer. Dialog headers must keep theirs.
    private const string StickyPageHeader = SurfaceAncestor +
        """ [data-sticky]:is([class^="shell-"], [class*=" shell-"])""" + OutsideSettingsOverlay + ActivePage;
    private const string ApplicationMenuShell = """:root[data-codex-window-chrome="application-menu"] """ + ActiveShell;
    private const string ApplicationMenuBar = $$"""
        {{ApplicationMenuShell}} [data-app-shell-titlebar][data-app-shell-application-menu-bar="true"],
        {{ApplicationMenuShell}} [data-app-shell-frame][data-app-shell-application-menu-bar="true"] [class~="h-toolbar-sm"]:has(> [role="menubar"])
        """;

    // Route wrappers, the shell backing layer and token-painted panes sit above the shell background.
    // Give Chromium individual class and attribute keys. A single giant :is() makes every
    // inserted message pay for all the alternatives, even when none of them can match.
    // Check the parent chain before :has() so unrelated transcript rows skip the footer lookup.
    private const string FooterLayer = ":is(" + SurfaceAncestor +
        " .thread-scroll-container > *):has(> [data-thread-scroll-footer])" + ActivePage;
    // Class-based routes can mount under the root without a shell frame.
    private const string RootLayers = $$"""
        #root:has([data-app-shell-frame]{{ActivePage}}, {{MainSurface}}),
        #root > div:has(> [data-app-shell-frame]{{ActivePage}}, > {{SurfaceAncestor}}{{ActivePage}})
        """;
    private static readonly string[] ShellSelectors =
    [
        .. Scope("", "[data-app-shell-frame]", "[data-app-shell-page-surface]", "[data-app-shell-surface-backing]",
            "[data-app-shell-main-pane]", "[data-app-shell-workspace]", "[data-app-shell-main-titlebar]",
            "[data-app-shell-titlebar]", "[data-sidebar-navigation-root]" + NotFloating),
        DockedSidebar
    ];
    private static readonly string[] BackgroundSelectors =
    [
        ApplicationMenuBar, MainSurface,
        .. Scope(SurfaceAncestor + " ",
            "[data-app-shell-main-content-layout]", """[role="main"]""", ".thread-scroll-container",
            Messaging, Messaging + " .thread-pane", Messaging + " .composer-disclaimer",
            "[data-app-shell-focus-area] > div.bg-surface:not([role])" + OutsideSettingsOverlay,
            """[data-app-shell-focus-area="main"] > div > .h-full[class~="electron:bg-surface"]""" + SettingsSurface,
            """[data-app-shell-focus-area="main"] [data-settings-panel] > [class~="electron:bg-surface"]""" + SettingsSurface,
            """[data-settings-panel] > div:is(.bg-surface, [class~="electron:bg-surface"])""" + SettingsSurface,
            """[data-settings-panel] div[role="tabpanel"].min-h-full.w-full.flex-col.bg-surface""" + OutsideSettingsOverlay,
            "[data-app-shell-fade]", ".app-shell-content-fade", """[aria-hidden="true"][class*="app-shell-content-fade"]""",
            "[data-composer-body]", "[data-composer-utility-rail]", """[data-composer-attachment-pill]:not(button, [role="button"])""",
            "[data-thread-scroll-footer]",
            """.thread-scroll-container .pointer-events-none.absolute.z-0:is(.from-surface, [class~="bg-surface"])""",
            TurnDiffCard, TaskSummary, TaskSummaryHeader,
            ReviewBacking, ReviewScroll, ReviewFile, ReviewFileHeader, ReviewDiffHost,
            "[data-app-shell-pane-frame]",
            "[data-app-shell-pane-content-viewport]" + OutsideSettingsOverlay,
            ":is([data-app-shell-pane-frame], [data-app-shell-pane-content-viewport]) > div.bg-surface:not([role])",
            "[data-app-shell-pane-content-viewport] > .absolute.inset-y-0.w-full > :is(div,section).h-full.bg-surface:not([role], .absolute, .sticky, .fixed, [aria-modal])",
            """[role="main"] > :is(div, section, aside).bg-token-main-surface-primary:not([role])""",
            TurnDiffCard + """ button[class~="bg-surface/70"]""" + Idle,
            """:is(.app-shell-main-content-top-fade, [class*="MainContentTopFade"], [data-app-shell-main-content-top-fade]):not(:has(*))""")
    ];

    private static readonly string BackgroundLayers = string.Join(",\n", BackgroundSelectors.Append(ComposerSurface).Append(FooterLayer));

    private static IEnumerable<string> Scope(string prefix, params string[] layers) =>
        layers.Select(layer => prefix + layer + ActivePage);

    private const string ElementVisibilityCheck = "element.checkVisibility({ visibilityProperty: true, opacityProperty: true })";

    private const string IsVisible = $$"""
        element => {
            const rect = element.getBoundingClientRect();
            return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.right > 0 &&
                rect.top < window.innerHeight && rect.left < window.innerWidth &&
                {{ElementVisibilityCheck}};
        }
        """;

    // Readiness and tint only need one visible surface. A cached route can precede the visible one.
    internal static readonly string SurfaceReadyExpression = $$"""
        (() => {
            const selector = '{{MainSurface}}';
            const visible = {{IsVisible}};
            const first = document.querySelector(selector);
            return !!first && (visible(first) ||
                [...document.querySelectorAll(selector)].some(element => element !== first && visible(element)));
        })()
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
    private static readonly string StructuralProbe = $$"""
        const structureClear = layers => {
            const visible = {{IsVisible}};
            const clear = paint => {
                if (paint.backgroundImage !== "none") return false;
                const color = paint.backgroundColor;
                // A transparent route wrapper can retain its RGB channels or use modern color syntax.
                return color === "rgba(0, 0, 0, 0)" || color.endsWith(" / 0)") ||
                    (color.startsWith("rgba(") && color.endsWith(", 0)"));
            };
            // A new route wrapper can cover the image without matching any known shell selector.
            // Walk up from the matched surfaces without searching every ancestor in the transcript.
            for (const surface of layers(`{{MainSurface}}`)) {
                for (let parent = surface.parentElement; parent && parent !== document.body; parent = parent.parentElement) {
                    if (!clear(getComputedStyle(parent)) && visible(parent) && visible(surface))
                        return false;
                }
                // A new page can cover the main surface from inside it. Inspect only direct wrappers,
                // without clearing unknown controls, floating panels or cards in the transcript.
                for (const page of surface.children) {
                    if (clear(getComputedStyle(page)) || !page.matches(`{{SettingsSurface}}{{ActivePage}}`) ||
                        page.hasAttribute("data-floating") || !visible(page)) continue;
                    const area = surface.getBoundingClientRect();
                    const box = page.getBoundingClientRect();
                    const width = Math.min(area.right, box.right) - Math.max(area.left, box.left);
                    const height = Math.min(area.bottom, box.bottom) - Math.max(area.top, box.top);
                    if (width >= area.width * 0.75 && height >= area.height * 0.75) return false;
                }
            }
            // The root rules can only match the root and its direct children. Avoid querying every
            // div in a long conversation for a possible route wrapper.
            for (const root of layers("#root")) {
                for (const layer of [root, ...root.children]) {
                    if (!clear(getComputedStyle(layer)) && layer.matches(`{{RootLayers}}`) && visible(layer))
                        return false;
                }
            }
            // Only a layer that still paints needs a viewport check.
            // Separate queries let Chromium use each selector's own fast path on a long transcript.
            for (const selector of {{JsonSerializer.Serialize(ShellSelectors.Concat(BackgroundSelectors))}}) {
                for (const layer of layers(selector)) {
                    if (!clear(getComputedStyle(layer)) && visible(layer))
                        return false;
                }
            }
            for (const bar of layers(`{{ApplicationMenuBar}}`)) {
                if (!visible(bar)) continue;
                const paint = getComputedStyle(bar);
                if (paint.boxShadow !== "none" || paint.backdropFilter !== "none" ||
                    (parseFloat(paint.borderBottomWidth) > 0 && paint.borderBottomColor !== "rgba(0, 0, 0, 0)"))
                    return false;
            }
            // Match generated class names only inside a composer, once for both paint and blur.
            const composerCovered = composer => {
                const paint = getComputedStyle(composer);
                return (!clear(paint) || paint.backdropFilter !== "none") && visible(composer);
            };
            for (const layout of layers(`{{ComposerLayout}}`)) {
                if (composerCovered(layout)) return false;
                for (const child of layout.querySelectorAll(`{{NestedComposer}}`)) {
                    if (composerCovered(child)) return false;
                }
            }
            for (const header of layers(`{{StickyPageHeader}}`)) {
                if (!clear(getComputedStyle(header, "::before")) && visible(header)) return false;
            }
            for (const wrap of layers(`{{ComposerWrap}}`)) {
                const paint = getComputedStyle(wrap);
                if (parseFloat(paint.borderBottomWidth) > 0 && paint.borderBottomColor !== "rgba(0, 0, 0, 0)" && visible(wrap))
                    return false;
            }
            for (const sidebar of layers(`{{DockedSidebar}}`)) {
                if (!clear(getComputedStyle(sidebar, "::after")) && visible(sidebar))
                    return false;
            }
            // Start with the direct child instead of matching :has() against every possible parent.
            for (const child of layers("[data-thread-scroll-footer]")) {
                const footer = child.parentElement;
                if (!footer?.matches(`{{FooterLayer}}`)) continue;
                if ((!clear(getComputedStyle(footer)) || !clear(getComputedStyle(footer, "::before")) ||
                        !clear(getComputedStyle(footer, "::after"))) && visible(footer))
                    return false;
            }
            for (const header of layers(`{{SurfaceAncestor}} {{TaskSummaryHeader}}{{ActivePage}}`)) {
                if (visible(header) && !clear(getComputedStyle(header, "::before")))
                    return false;
            }
            for (const host of layers(`{{SurfaceAncestor}} {{ReviewDiffHost}}{{ActivePage}}`)) {
                if (!visible(host) || !host.shadowRoot) continue;
                for (const layer of host.shadowRoot.querySelectorAll("[data-diffs-header], [data-diff], [data-file]")) {
                    if (!clear(getComputedStyle(layer)) && visible(layer))
                        return false;
                }
            }
            return true;
        };
        """;

    internal static readonly string VerifyFunction = $$"""
        (async (expectedSurfacePercent, palette) => {
            {{TintProbe}}
            {{StructuralProbe}}
            {{PaletteProbe}}
            const verifyPage = expectedImage => {
                // Reuse matching nodes only within this synchronous pass. Decoding can change the route.
                const matches = new Map();
                const layers = selector => {
                    if (!matches.has(selector)) matches.set(selector, document.querySelectorAll(selector));
                    return matches.get(selector);
                };
                if (![...layers('{{MainSurface}}')].some({{IsVisible}})) return "surface-missing";
                if (palette ? !paletteVisible() :
                    getComputedStyle(document.documentElement).getPropertyValue("--desktop-manager-palette").trim())
                    return "background-covered";
                if (expectedSurfacePercent !== null) {
                    const tint = verifyTint();
                    if (tint !== "verified") return tint;
                }
                if (expectedImage && getComputedStyle(document.documentElement).backgroundImage !== expectedImage)
                    return "background-missing";
                return structureClear(layers) ? "verified" : "background-covered";
            };
            // Route transitions can cover the wallpaper on several consecutive probes. Check paint before reading the image.
            const initial = verifyPage();
            if (initial !== "verified" || expectedSurfacePercent === null) return initial;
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
            return verifyPage(art);
        })
        """;

    // A transparency change rewrites only the tint. Check that the root still has a URL image without
    // serializing or decoding it again. The full probe verifies the actual wallpaper when it is applied.
    internal static readonly string TintFunction = $$"""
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

    internal static string VerifyExpression(int? transparency, ThemePalette? palette = null)
    {
        if (transparency is null && palette is null)
            throw new ArgumentException("A theme needs a wallpaper or a palette.");
        var surface = transparency is int value
            ? WallpaperTransparency.SurfacePercent(value).ToString(CultureInfo.InvariantCulture) : "null";
        var colors = palette is null ? "" : ", " + JsonSerializer.Serialize(PaletteExpectation(palette));
        return $"{VerifyFunction}({surface}{colors})";
    }

    internal static string TintExpression(int transparency) =>
        FormattableString.Invariant($"{TintFunction}({WallpaperTransparency.SurfacePercent(transparency)})");

    // Inherit one stable flag from the root. Repeating :has() on ancestors of shell layers
    // forces Chromium to recheck the transcript when history, settings or the sidebar changes.
    private static readonly byte[] SurfaceRules = Encoding.UTF8.GetBytes($$"""
            @container style(--desktop-manager-backdrop) {
                {{RootLayers}},
                {{string.Join(",\n", ShellSelectors)}},
                {{DockedSidebar}}::after {
                    background: transparent !important;
                }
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
            {{ComposerWrap}} {
                border-bottom-color: transparent !important;
            }
            {{SurfaceAncestor}} {{Messaging}} :is(.message-row .dot-answer-part > .message-inline-actions,
                .conversation-footer .typing-indicator:not(:empty)){{ActivePage}},
            {{SurfaceAncestor}} :is(button[data-composer-attachment-pill],
                [data-composer-leading-controls] button.bg-surface){{Idle}}{{ActivePage}} {
                background-color: rgb(from var(--color-surface, Canvas) r g b / 72%) !important;
            }
            {{SurfaceAncestor}} button[data-composer-attachment-pill]{{Idle}}{{ActivePage}} {
                border-color: rgb(from currentColor r g b / 22%) !important;
            }
            {{StickyHeader}} {
                background-color: rgb(from var(--color-surface, Canvas) r g b / 88%) !important;
            }
            {{StickyHeader}}::after {
                background-image: linear-gradient(to bottom, rgb(from var(--color-surface, Canvas) r g b / 88%), transparent) !important;
            }
            {{SurfaceAncestor}} {{ReviewDiffHost}}{{ActivePage}} {
                /* The shadow tree derives its wallpaper-facing background from this inherited token. */
                --color-surface: transparent !important;
            }
            {{ApplicationMenuShell}} :is(#application-menu-content[data-radix-menubar-content], [data-radix-menubar-sub-content]) {
                background-color: rgb(from var(--color-codex-application-menu, Canvas) r g b / 80%) !important;
            }
            {{StickyPageHeader}}::before,
            {{SurfaceAncestor}} {{TaskSummaryHeader}}{{ActivePage}}::before,
            {{FooterLayer}}::before,
            {{FooterLayer}}::after {
                background: transparent !important;
            }
            """ + "}");

    private static ReadOnlySpan<byte> ImageRules => """
            ") !important;
                --desktop-manager-backdrop: image;
                background-position: center !important;
                background-repeat: no-repeat !important;
                background-size: cover !important;
                background-attachment: fixed !important;
            }
            """u8;

    private const int EncodedBlock = 4 * 1024;

    internal static void WriteCss(ValidatedTheme theme, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        theme.Manifest.Validate();
        var wallpaper = theme.Manifest.Wallpaper;
        var palette = theme.Palette;
        if (wallpaper is null || theme.WallpaperBytes.IsEmpty)
        {
            if (palette is null)
            {
                writer.WriteStringValue(theme.Manifest.Css);
                return;
            }
            if (theme.Manifest.Css.Length != 0)
                writer.WriteStringValueSegment(Encoding.UTF8.GetBytes(theme.Manifest.Css), isFinalSegment: false);
            writer.WriteStringValueSegment("\n@media (forced-colors: none) {"u8, isFinalSegment: false);
            writer.WriteStringValueSegment(Encoding.UTF8.GetBytes(PaletteRules(palette, false, theme.Manifest.Css.Length != 0)), isFinalSegment: false);
            FinishSurfaceRules(writer);
            return;
        }

        var mime = wallpaper.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg";
        // Chromium drops a declaration that mixes var() with a multi-megabyte data URL, so the
        // wallpaper and its tint stay in separate rules on separate elements. The tint lives in its
        // own stylesheet, so changing the transparency never repeats this transfer.
        // Register this once with the image. Re-registering it on each slider tick invalidates the document.
        // A negative initial value cannot satisfy the probe when the tint sheet goes missing.
        var prefix = $$"""
            {{theme.Manifest.Css}}
            @property --desktop-manager-wallpaper-tint {
                syntax: "<percentage>";
                inherits: false;
                initial-value: -1%;
            }
            @media (forced-colors: none) {
            {{(palette is null ? "" : PaletteRules(palette, true, theme.Manifest.Css.Length != 0))}}
            html:has({{MainSurface}}) {
                background-image: url("data:{{mime}};base64,
            """;
        writer.WriteStringValueSegment(Encoding.UTF8.GetBytes(prefix), isFinalSegment: false);
        const int bytesPerBlock = EncodedBlock / 4 * 3;
        Span<byte> encoded = stackalloc byte[EncodedBlock];
        var remaining = theme.WallpaperBytes.Span;
        while (!remaining.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(remaining.Length, bytesPerBlock);
            if (Base64.EncodeToUtf8(remaining[..length], encoded, out var consumed, out var written) != OperationStatus.Done)
                throw new InvalidOperationException("Unable to encode the wallpaper.");
            writer.WriteStringValueSegment(encoded[..written], isFinalSegment: false);
            remaining = remaining[consumed..];
        }
        writer.WriteStringValueSegment(ImageRules, isFinalSegment: false);
        FinishSurfaceRules(writer);
    }

    private static void FinishSurfaceRules(Utf8JsonWriter writer)
    {
        // A single large suffix can make Utf8JsonWriter grow and copy the entire multi-megabyte request.
        ReadOnlySpan<byte> rules = SurfaceRules;
        while (rules.Length > EncodedBlock)
        {
            writer.WriteStringValueSegment(rules[..EncodedBlock], isFinalSegment: false);
            rules = rules[EncodedBlock..];
        }
        writer.WriteStringValueSegment(rules, isFinalSegment: true);
    }

    /// <summary>
    /// Writes the single layer between the wallpaper and the interface. The surface colour keeps
    /// (100 - transparency)% so the wallpaper stays visible at the chosen transparency, and every
    /// other pane stays transparent so nothing stacks on top of this layer.
    /// </summary>
    internal static void WriteTint(int transparency, Utf8JsonWriter writer)
    {
        var percent = WallpaperTransparency.SurfacePercent(transparency).ToString(CultureInfo.InvariantCulture);
        // Reuse the image flag. An orphaned tint must stay inert during Restore or a switch to a gradient.
        // Use the theme's RGB channels and replace its alpha with the slider's surface percentage.
        var color = transparency == WallpaperTransparency.Maximum
            ? "transparent"
            : "rgb(from var(--desktop-manager-surface, var(--color-token-main-surface-primary, var(--color-surface, Canvas))) r g b / var(--desktop-manager-wallpaper-tint))";
        writer.WriteStringValue($$"""
            @media (forced-colors: none) {
                @container style(--desktop-manager-backdrop: image) {
                    body {
                        --desktop-manager-wallpaper-tint: {{percent}}%;
                        background-color: {{color}} !important;
                        background-image: none !important;
                    }
                }
            }
            """);
    }
}
