using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Core.Tests;

public sealed class ThemeManifestTests
{
    [Theory]
    [InlineData("body {color: #abc; background-color: #102030; font-family: system-ui}")]
    [InlineData("body ::selection {color: #123456}")]
    [InlineData("body { ; color: #0Af;; } body ::selection { background-color: #DAAB33; }")]
    [InlineData("")]
    public void Accepts_the_approved_selector_and_value_set(string css) =>
        new ThemeManifest(1, "test-theme", "Theme", css, "assets/cover.png").Validate();

    [Theory]
    [InlineData("@import url(https://example.invalid/);")]
    [InlineData("body{background-image:url(https://example.invalid/)}")]
    [InlineData("body{background-color:expression(alert())}")]
    [InlineData("html { color:#000 }")]
    [InlineData("body { position: fixed }")]
    [InlineData("body { color:#000 !important }")]
    [InlineData("body { color:#000; color:#fff }")]
    [InlineData("body ::selection { font-family: system-ui }")]
    public void Refuses_unsafe_or_unregistered_CSS(string css) =>
        Assert.Throws<InvalidDataException>(() => new ThemeManifest(1, "test", "Theme", css, null).Validate());

    [Theory]
    [InlineData("0", true)]
    [InlineData("theme-1", true)]
    [InlineData("-theme", false)]
    [InlineData("Theme", false)]
    [InlineData("a/b", false)]
    [InlineData("中", false)]
    public void Theme_and_wallpaper_names_use_the_same_identifier_rules(string name, bool valid)
    {
        Assert.Equal(valid, ThemeManifest.IsIdentifier(name));
        Assert.Equal(valid, ThemeManifest.IsWallpaperPath($"assets/{name}.jpeg"));
    }
}
