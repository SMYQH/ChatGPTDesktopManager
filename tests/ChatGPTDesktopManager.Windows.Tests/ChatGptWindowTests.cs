using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class ChatGptWindowTests
{
    [Fact]
    public void RestoringAProcessThatIsNotRunningReportsFailureInsteadOfThrowing()
    {
        Assert.False(ChatGptWindow.RestoreForeground(int.MaxValue));
    }
}
