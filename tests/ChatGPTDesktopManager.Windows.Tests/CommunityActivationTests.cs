using ChatGPTDesktopManager.Windows.Community;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class CommunityActivationTests
{
    [Theory]
    [InlineData("dreamskin://apply?version=ver_123", "ver_123")]
    [InlineData("dreamskin://apply/?version=ver_123", "ver_123")]
    [InlineData("dreamskin://apply/extra?version=ver_123", null)]
    [InlineData("dreamskin://apply/?version=ver_123&apply=quiet", null)]
    [InlineData("dreamskin://apply?version=ver_123&apply=quiet", null)]
    [InlineData("dreamskin://apply?version=file:///C:/foo", null)]
    [InlineData("dreamskin://apply?version=ver_123%26x", null)]
    [InlineData("dreamskin://apply?version=https://theme.example/test.zip", null)]
    [InlineData("dreamskin://apply?version=ver_123#fragment", null)]
    [InlineData("dreamskin://apply@attacker.example?version=ver_123", null)]
    public void ValidatesOnlyTheVersionIdentifier(string uri, string? id) =>
        Assert.Equal(id, CommunityUriActivationHandler.ReadVersionId(uri));
}
