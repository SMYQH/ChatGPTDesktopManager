using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Core.Tests;

public sealed class PackageReleaseTests
{
    [Theory]
    [InlineData("http://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix", "OpenAI.Codex", 0)]
    [InlineData("https://example.invalid/codex-app-prod/ChatGPT-x64.msix", "OpenAI.Codex", 0)]
    [InlineData("https://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix?unexpected=1", "OpenAI.Codex", 0)]
    [InlineData("https://persistent.oaistatic.com/codex-app-prod/ChatGPT-arm64.msix", "OpenAI.Codex", 0)]
    [InlineData("https://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix", "Other.App", 0)]
    [InlineData("https://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix", "OpenAI.Codex", 99)]
    public void Rejects_invalid_origin_or_identity(string uri, string identity, int architecture)
    {
        Assert.ThrowsAny<ArgumentException>(() => new PackageRelease(
            new Version(26, 1123, 13983, 0), (PackageArchitecture)architecture, new Uri(uri), 2048,
            PackageRelease.OfficialPublisher, identity));
    }
}
