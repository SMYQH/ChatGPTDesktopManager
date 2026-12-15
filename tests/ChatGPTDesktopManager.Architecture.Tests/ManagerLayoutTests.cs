using System.Xml.Linq;

namespace ChatGPTDesktopManager.Architecture.Tests;

public sealed class ManagerLayoutTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string Views = Path.Combine(AppContext.BaseDirectory, "Views");

    private static XElement Named(XContainer page, string name) =>
        page.Descendants().Single(node => (string?)node.Attribute(Xaml + "Name") == name);

    [Fact]
    public void Fixed_debugger_warning_keeps_outer_padding_after_the_last_button_row()
    {
        var shell = XDocument.Load(Path.Combine(Views, "ShellPage.xaml"));
        var warning = Named(shell, "ThemeNotice");
        var viewport = Named(shell, "WarningViewport");
        var body = Named(shell, "BodyScroll");
        Assert.Same(viewport.Parent, body.Parent);
        Assert.Equal("1", (string?)body.Attribute("Grid.Row"));
        Assert.Same(viewport, warning.Parent);
        Assert.Equal("WarningViewport", (string?)viewport.Attribute("AutomationProperties.AutomationId"));
        Assert.Equal("Warning", (string?)warning.Attribute("Severity"));
        Assert.Equal("False", (string?)warning.Attribute("IsClosable"));
        Assert.Equal("ThemeDebuggerWarning", (string?)warning.Attribute("AutomationProperties.AutomationId"));
        var row = warning.Elements().Single(element => element.Name.LocalName == "WrapPanel");
        // The InfoBar template reserves space below its message. The row supplies the trailing insets.
        Assert.Equal("0,0,16,16", (string?)row.Attribute("Margin"));
        Assert.Equal(["OnRestoreTheme", "OnForceExit"], row.Elements().Select(item => (string?)item.Attribute("Click")));

        var appearance = XDocument.Load(Path.Combine(Views, "AppearancePage.xaml"));
        var close = Named(appearance, "CloseForEnableButton");
        Assert.Equal("Collapsed", (string?)close.Attribute("Visibility"));
        Assert.Equal("OnCloseForEnable", (string?)close.Attribute("Click"));
        Assert.Same(Named(appearance, "StartButton").Parent, close.Parent);
    }

    [Fact]
    public void Adaptive_pages_define_a_narrow_state_even_before_the_first_window_resize()
    {
        // Reopening a cached page below its only trigger can otherwise retain the previous wide layout.
        foreach (var page in new[] { "InstallPage", "AppearancePage", "UpdateSchedulePage", "SettingsPage" })
        {
            var xml = XDocument.Load(Path.Combine(Views, page + ".xaml"));
            var group = Assert.Single(xml.Descendants(), item => item.Name.LocalName == "VisualStateGroup");
            var widths = group.Descendants().Where(item => item.Name.LocalName == "AdaptiveTrigger")
                .Select(trigger => (int)trigger.Attribute("MinWindowWidth")!).ToArray();
            Assert.Contains(0, widths);
            Assert.Contains(widths, value => value > 420 && value <= 1160);
        }
    }

    [Fact]
    public void Localized_buttons_can_wrap_without_horizontal_scroll_or_fixed_heights()
    {
        var buttons = Directory.EnumerateFiles(Views, "*.xaml")
            .SelectMany(path => XDocument.Load(path).Descendants())
            .Where(item => item.Name.LocalName is "Button" or "HyperlinkButton").ToArray();
        Assert.NotEmpty(buttons);
        foreach (var button in buttons)
        {
            Assert.Equal("{StaticResource WrappingButtonLabel}", (string?)button.Attribute("ContentTemplate"));
            Assert.Null(button.Attribute("Height"));
            Assert.DoesNotContain(button.Ancestors(), p => p.Name.LocalName == "StackPanel"
                && (string?)p.Attribute("Orientation") == "Horizontal");
        }
    }
}
