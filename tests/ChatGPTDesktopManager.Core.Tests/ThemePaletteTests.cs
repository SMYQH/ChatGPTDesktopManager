using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Core.Tests;

public sealed class ThemePaletteTests
{
    [Fact]
    public void BuiltInsUseDistinctIdsAndContrastingTextInBothModes()
    {
        Assert.Empty(typeof(ThemePalette).GetConstructors());
        Assert.Equal(["tidepool", "iris", "ember"], ThemePalette.All.Select(p => p.Id));
        foreach (var palette in ThemePalette.All)
        {
            var theme = ValidatedTheme.FromPalette(palette);
            theme.Manifest.Validate();
            Assert.Empty(theme.Manifest.Css);
            Assert.Null(theme.Manifest.Wallpaper);
            Assert.True(theme.WallpaperBytes.IsEmpty);
            Assert.Same(palette, theme.Palette);
            foreach (var colors in new[] { palette.Light, palette.Dark })
            {
                AssertContrast(colors.Surface, colors.Accent);
                AssertContrast(colors.Ink, colors.Surface);
                AssertContrast(colors.Ink, colors.Glow);
                AssertContrast(colors.Ink, colors.Selection);
            }
        }
    }

    private static void AssertContrast(uint foreground, uint background)
    {
        static double Linear(uint channel)
        {
            var value = (channel & 255) / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(uint rgb) =>
            0.2126 * Linear(rgb >> 16) + 0.7152 * Linear(rgb >> 8) + 0.0722 * Linear(rgb);
        var a = Luminance(foreground);
        var b = Luminance(background);
        var ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        Assert.True(ratio >= 4.5, $"Insufficient contrast for #{foreground:X6} on #{background:X6} ({ratio:F2}).");
    }
}
