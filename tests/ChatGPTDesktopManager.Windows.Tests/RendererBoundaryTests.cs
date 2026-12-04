using System.Text;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class RendererBoundaryTests
{
    [Fact]
    public void DebugArgumentsUseLoopbackAndDefaultProfile()
    {
        Assert.Equal("--remote-debugging-address=127.0.0.1 --remote-debugging-port=43210",
            ChatGptDebugLauncher.DebugArguments(43210));
    }

    [Theory]
    [InlineData("app://-/index.html", "ws://127.0.0.1:43210/devtools/page/abc", true)]
    [InlineData("app://-/index.html?initialRoute=%2Fhome", "ws://127.0.0.1:43210/devtools/page/abc", true)]
    [InlineData("https://chatgpt.com/", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("app://-/application-network", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("app://-/detached-window.html", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("app://fs/index.html", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("app://-/broken/../index.html", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("https://chatgpt.com:444/", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("https://another.example/", "ws://127.0.0.1:43210/devtools/page/abc", false)]
    [InlineData("app://-/index.html", "ws://192.0.2.1:43210/devtools/page/abc", false)]
    [InlineData("app://-/index.html", "ws://127.0.0.1:43211/devtools/page/abc", false)]
    [InlineData("app://-/index.html", "ws://127.0.0.1:43210/devtools/page/xyz", false)]
    public void RejectsUnexpectedEndpoints(string page, string socket, bool allowed)
    {
        var json = $$"""[{"type":"page","id":"abc","url":"{{page}}","webSocketDebuggerUrl":"{{socket}}"}]""";
        var bytes = Encoding.UTF8.GetBytes(json);
        if (allowed)
            Assert.Equal(socket, LoopbackCdpConnection.ReadPageEndpoint(bytes, "127.0.0.1:43210").AbsoluteUri);
        else
            Assert.Throws<InvalidDataException>(() => LoopbackCdpConnection.ReadPageEndpoint(bytes, "127.0.0.1:43210"));
    }
}
