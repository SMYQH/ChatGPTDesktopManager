using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Core.Tests;

public sealed class ThemeManifestTests
{
    [Theory]
    [InlineData("body {color: #abc; background-color: #102030; font-family: system-ui}")]
    [InlineData("body ::selection {color: #123456}")]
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
    public void Refuses_unsafe_or_unregistered_CSS(string css) =>
        Assert.Throws<InvalidDataException>(() => new ThemeManifest(1, "test", "Theme", css, null).Validate());
}
