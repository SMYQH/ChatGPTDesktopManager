using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static partial class WallpaperStyle
{
    // Native hover, keyboard, drag, menu and loading feedback always take precedence.
    private const string SelectedAtRest = """
        :not(:hover, :active, :focus-visible, :disabled, [aria-disabled="true"], [aria-busy="true"],
            [aria-expanded="true"], [aria-pressed="true"], [aria-pressed="mixed"], [data-state="open"], [data-loading="true"])
        """;

    private static string PaletteRules(ThemePalette palette, bool hasWallpaper, bool hasArchiveCss)
    {
        var day = palette.Light;
        var night = palette.Dark;
        // The archive's text color can depend on the body fill replaced by the palette.
        // Keep native inherited colors for ordinary wallpapers and standalone palettes.
        var foreground = hasArchiveCss ? "color: var(--desktop-manager-ink) !important;" : "";
        var backdrop = hasWallpaper ? "" : """
                --desktop-manager-backdrop: gradient;
                background-image:
                    radial-gradient(ellipse 82% 110% at 0% 0%, var(--desktop-manager-glow), transparent 76%),
                    radial-gradient(ellipse 54% 80% at 100% 100%, rgb(from var(--desktop-manager-glow) r g b / 64%), transparent 86%) !important;
                background-attachment: fixed !important;
            """;
        return $$"""
            html:has({{MainSurface}}) {
                --desktop-manager-palette: {{palette.Id}};
                --desktop-manager-surface: light-dark(#{{day.Surface:X6}}, #{{night.Surface:X6}});
                --desktop-manager-glow: light-dark(#{{day.Glow:X6}}, #{{night.Glow:X6}});
                --desktop-manager-ink: light-dark(#{{day.Ink:X6}}, #{{night.Ink:X6}});
                --desktop-manager-accent: light-dark(#{{day.Accent:X6}}, #{{night.Accent:X6}});
                --desktop-manager-selection: light-dark(#{{day.Selection:X6}}, #{{night.Selection:X6}});
                background-color: var(--desktop-manager-surface) !important;
                {{backdrop}}
            }
            @container style(--desktop-manager-palette: {{palette.Id}}) {
                body {
                    accent-color: var(--desktop-manager-accent) !important;
                    {{foreground}}
                    {{(hasWallpaper ? "" : "background: transparent !important;")}}
                }
                {{SurfaceAncestor}}{{ActivePage}}::selection {
                    background-color: var(--desktop-manager-selection) !important;
                    color: var(--desktop-manager-ink) !important;
                }
                {{DockedSidebar}} {
                    box-shadow: inset -1px 0 rgb(from var(--desktop-manager-accent) r g b / 20%) !important;
                }
                [data-sidebar-navigation-root] :is([aria-current="page"], [data-app-action-sidebar-thread-selected="true"]){{NotFloating}}{{SelectedAtRest}}{{OutsideSettingsOverlay}}{{ActivePage}},
                {{SurfaceAncestor}} [data-settings-panel] [role="tab"][aria-selected="true"]{{SelectedAtRest}}{{OutsideSettingsOverlay}}{{ActivePage}} {
                    color: var(--desktop-manager-ink) !important;
                    background-color: rgb(from var(--desktop-manager-selection) r g b / 86%) !important;
                    box-shadow: inset 3px 0 var(--desktop-manager-accent) !important;
                }
                {{SurfaceAncestor}} [data-user-message-bubble]:not(button, [role="button"], [contenteditable="true"]){{OutsideSettingsOverlay}}{{ActivePage}} {
                    --color-text-user-message: var(--desktop-manager-ink);
                    color: var(--desktop-manager-ink) !important;
                    background-color: rgb(from var(--desktop-manager-selection) r g b / 90%) !important;
                }
                {{SurfaceAncestor}} [data-composer-layout]:not([data-composer-layout] [data-composer-layout], [data-composer-drag-active="true"], :focus-visible){{OutsideSettingsOverlay}}{{ActivePage}} {
                    caret-color: var(--desktop-manager-accent) !important;
                    box-shadow: inset 0 0 0 1px rgb(from var(--desktop-manager-accent) r g b / 38%) !important;
                    &:focus-within {
                        box-shadow: inset 0 0 0 2px var(--desktop-manager-accent) !important;
                    }
                }
                {{SurfaceAncestor}} [data-composer-trailing-controls] button.bg-composer-primary{{Idle}}{{OutsideSettingsOverlay}}{{ActivePage}} {
                    background-color: var(--desktop-manager-accent) !important;
                    color: var(--desktop-manager-surface) !important;
                }
            }
            """;
    }

    internal static object PaletteExpectation(ThemePalette palette)
    {
        static int[] Channels(uint color) => [(int)(color >> 16), (int)(color >> 8 & 255), (int)(color & 255)];
        static object Colors(PaletteColors colors) => new
        {
            surface = Channels(colors.Surface), accent = Channels(colors.Accent), glow = Channels(colors.Glow)
        };
        return new { id = palette.Id, light = Colors(palette.Light), dark = Colors(palette.Dark) };
    }

    // A stale palette or a surviving body fill can hide the new theme even if the transfer succeeded.
    private const string PaletteProbe = """
        const paletteVisible = () => {
            const root = getComputedStyle(document.documentElement);
            const body = getComputedStyle(document.body);
            const scheme = root.colorScheme;
            const dark = scheme.includes("dark") && (!scheme.includes("light") || matchMedia("(prefers-color-scheme: dark)").matches);
            const colors = dark ? palette.dark : palette.light;
            const rgb = channels => "rgb(" + channels.join(", ") + ")";
            if (root.getPropertyValue("--desktop-manager-palette").trim() !== palette.id ||
                root.backgroundColor !== rgb(colors.surface) || body.accentColor !== rgb(colors.accent))
                return false;
            const matchesSrgb = (match, channels) => !!match &&
                channels.every((value, i) => Math.abs(value - 255 * Number(match[i+1])) < 0.1);
            if (expectedSurfacePercent === null) {
                // Compare both computed layers. An unrelated solid radial gradient is an opaque cover.
                const first = "radial-gradient(82% 110% at 0% 0%, " + rgb(colors.glow) + ", rgba(0, 0, 0, 0) 76%), ";
                const layers = root.backgroundImage;
                if (!layers.startsWith(first) || body.backgroundColor !== "rgba(0, 0, 0, 0)" ||
                    body.backgroundImage !== "none") return false;
                const second = /^radial-gradient\(54% 80% at 100% 100%, color\(srgb ([\d.]+) ([\d.]+) ([\d.]+) \/ 0\.64\), rgba\(0, 0, 0, 0\) 86%\)$/;
                return matchesSrgb(second.exec(layers.slice(first.length)), colors.glow);
            }
            if (expectedSurfacePercent === 0) return true;
            const tint = /^color\(srgb ([\d.]+) ([\d.]+) ([\d.]+)/.exec(body.backgroundColor);
            return matchesSrgb(tint, colors.surface);
        };
        """;
}
