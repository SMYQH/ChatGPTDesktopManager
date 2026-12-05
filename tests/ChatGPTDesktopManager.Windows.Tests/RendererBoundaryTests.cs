using System.Text;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class RendererBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingTheRestartMarkerDoesNotClearRiskBeforeProcessExit(bool removeDirectory)
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            File.WriteAllText(marker, "pending");
            ChatGptProcessState processes = new([DateTimeOffset.UtcNow], HasUnknownProcess: false);
            var restarts = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(processes), () => restarts++);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);

            File.Delete(marker);
            if (removeDirectory)
                directory.Delete();

            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);
            var cancellationToken = TestContext.Current.CancellationToken;
            var pending = await session.RestoreAsync(cancellationToken);
            Assert.False(pending.AppearanceRestored);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, pending.PortStatus);
            Assert.Equal(0, restarts);

            processes = new([], HasUnknownProcess: true);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, (await session.RestoreAsync(cancellationToken)).PortStatus);
            Assert.Equal(0, restarts);

            processes = new([], HasUnknownProcess: false);
            var restored = await session.RestoreAsync(cancellationToken);
            Assert.True(restored.AppearanceRestored);
            Assert.Equal(CdpPortStatus.Closed, restored.PortStatus);
            Assert.Equal(CdpPortStatus.Closed, session.PortStatus);
            Assert.Equal(1, restarts);
        }
        finally
        {
            if (Directory.Exists(directory.FullName))
            {
                File.Delete(marker);
                directory.Delete();
            }
        }
    }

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
