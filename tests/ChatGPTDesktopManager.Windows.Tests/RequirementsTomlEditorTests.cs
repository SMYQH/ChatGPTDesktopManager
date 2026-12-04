using ChatGPTDesktopManager.Windows.Policy;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class RequirementsTomlEditorTests
{
    private readonly RequirementsTomlEditor _editor = new();

    [Theory]
    [InlineData("", "[features]\nin_app_updates = false\n")]
    [InlineData("[features]\r\nin_app_updates  =  true  # keep\r\nother = 1\r\n",
        "[features]\r\nin_app_updates  =  false  # keep\r\nother = 1\r\n")]
    [InlineData("features.\"in_app_updates\" = true\nx = 1\n",
        "features.\"in_app_updates\" = false\nx = 1\n")]
    [InlineData("features = { other = 1, in_app_updates = true }\n",
        "features = { other = 1, in_app_updates = false }\n")]
    [InlineData("features = { other = 1 }\n",
        "features = { other = 1, in_app_updates = false }\n")]
    [InlineData("[features]\nother = 1", "[features]\nin_app_updates = false\nother = 1")]
    public void Replaces_only_the_value_or_inserts_the_key(string before, string after)
    {
        Assert.Equal(after, _editor.SetInAppUpdates(before, false));
        Assert.False(_editor.GetInAppUpdates(after));
    }

    [Fact]
    public void Removes_the_assignment_but_preserves_the_comment_and_other_settings()
    {
        var edited = _editor.SetInAppUpdates("[features]\r\nin_app_updates = false # comment\r\nkeep = 1\r\n", null);
        Assert.Equal("[features]\r\n # comment\r\nkeep = 1\r\n", edited);
        Assert.Null(_editor.GetInAppUpdates(edited));
    }

    [Theory]
    [InlineData("[features]\nin_app_updates = false\nin_app_updates = true")]
    [InlineData("[features]\nin_app_updates = \"false\"")]
    [InlineData("[[features]]\nother = 1")]
    [InlineData("[broken")]
    public void Rejects_invalid_or_ambiguous_policy(string document) =>
        Assert.Throws<InvalidDataException>(() => _editor.SetInAppUpdates(document, false));
}
