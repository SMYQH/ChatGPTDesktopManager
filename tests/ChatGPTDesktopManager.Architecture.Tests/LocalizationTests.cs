using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ChatGPTDesktopManager.Architecture.Tests;

public sealed class LocalizationTests
{
    private static Dictionary<string, string> ReadStrings(string language) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Strings", language, "Resources.resw"))
            .Descendants("data").ToDictionary(element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value, StringComparer.Ordinal);

    [Fact]
    public void Both_languages_have_matching_keys_and_valid_format_placeholders()
    {
        var english = ReadStrings("en-US");
        var chinese = ReadStrings("zh-Hans");
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), chinese.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(chinese[key]), key);
            Assert.Equal(Placeholders(key, text), Placeholders(key, chinese[key]));
        }

        static string[] Placeholders(string key, string text)
        {
            _ = CompositeFormat.Parse(text);
            return Regex.Matches(text, @"\{\d+[^}]*\}").Select(match => key + match.Value)
                .Order(StringComparer.Ordinal).ToArray();
        }
    }

    [Theory]
    [InlineData("en-US", "without authentication", "Save your work")]
    [InlineData("zh-Hans", "无需身份验证", "保存工作")]
    public void Pending_debugger_warning_explains_risk_and_how_to_retry(string language, string risk, string save)
    {
        var strings = ReadStrings(language);
        var warning = strings["ThemeRecoveryWarning"];
        Assert.Contains(risk, strings["ThemeDebuggerRisk"], StringComparison.Ordinal);
        Assert.DoesNotContain(strings["ThemeRestore.Content"], strings["ThemeDebuggerRisk"], StringComparison.Ordinal);
        Assert.Contains(risk, warning, StringComparison.Ordinal);
        Assert.Contains(save, warning, StringComparison.Ordinal);
        Assert.Contains(strings["ThemeRestore.Content"], warning, StringComparison.Ordinal);
        Assert.DoesNotContain(strings["ThemeCloseForEnable.Content"], warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hans")]
    public void Shared_recovery_guidance_identifies_the_action_outside_diagnostics(string language)
    {
        var strings = ReadStrings(language);
        Assert.Contains(strings["Appearance"], strings["ThemeAppMustExit"], StringComparison.Ordinal);
        Assert.Contains(strings["ThemeCloseForEnable.Content"], strings["ThemeAppMustExit"], StringComparison.Ordinal);
        Assert.Contains(strings["ThemeRestore.Content"], strings["ThemeRestorePending"], StringComparison.Ordinal);
        Assert.Contains(strings["ThemeRestore.Content"], strings["ThemeRestoreRecordBlocked"], StringComparison.Ordinal);
        Assert.DoesNotContain(strings["ThemeCloseForEnable.Content"], strings["ThemeRestorePending"], StringComparison.Ordinal);
        Assert.Contains("AppXDeploymentServer", strings["DiagnosticRegistrationMismatch"], StringComparison.Ordinal);
    }

    [Fact]
    public void Every_localized_view_element_has_a_resource_property()
    {
        var keys = ReadStrings("en-US").Keys;
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var ids = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Views"), "*.xaml")
            .SelectMany(path => XDocument.Load(path).Descendants().Attributes(xaml + "Uid"))
            .Select(attribute => attribute.Value).Distinct(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(ids);
        foreach (var id in ids)
            Assert.True(keys.Any(key => key.StartsWith(id + ".", StringComparison.Ordinal)), $"Missing resource for {id}.");
    }
}
