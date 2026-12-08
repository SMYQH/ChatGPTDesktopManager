using System.ComponentModel;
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
    public async Task RestoreCanRetryAfterARecoveryFileLockWithoutRelaunchingEarly()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            File.WriteAllText(marker, "pending");
            var restarts = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([], HasUnknownProcess: false)), () => restarts++);
            var cancellationToken = TestContext.Current.CancellationToken;

            using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var blocked = await session.RestoreAsync(cancellationToken);
                Assert.True(blocked.AppearanceRestored);
                Assert.True(blocked.RecordCleanupFailed);
                Assert.Equal(CdpPortStatus.ClosureUnconfirmed, blocked.PortStatus);
                Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);
                Assert.True(File.Exists(marker));
                Assert.Equal(0, restarts);
            }

            var restored = await session.RestoreAsync(cancellationToken);
            Assert.True(restored.AppearanceRestored);
            Assert.False(restored.RecordCleanupFailed);
            Assert.Equal(CdpPortStatus.Closed, restored.PortStatus);
            Assert.False(File.Exists(marker));
            Assert.Equal(1, restarts);
        }
        finally
        {
            File.Delete(marker);
            directory.Delete();
        }
    }

    [Fact]
    public void DebugArgumentsUseLoopbackAndDefaultProfile()
    {
        Assert.Equal("--remote-debugging-address=127.0.0.1 --remote-debugging-port=43210",
            ChatGptDebugLauncher.DebugArguments(43210));
    }

    [Fact]
    public void WallpaperProfileLaunchPassesTheFullProfilePathAsOneArgument()
    {
        const string executable = @"C:\Program Files\WindowsApps\OpenAI.Codex\app\ChatGPT.exe";
        const string profile = @"C:\Manager Data\WallpaperProfile";
        var launch = ChatGptDebugLauncher.CreateWallpaperLaunch(executable, profile);

        Assert.Equal(executable, launch.FileName);
        Assert.Equal(["--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0",
            "--user-data-dir=" + profile], launch.ArgumentList);
        Assert.Equal("""
            --remote-debugging-address=127.0.0.1 --remote-debugging-port=0 "--user-data-dir=C:\Manager Data\WallpaperProfile"
            """, ChatGptDebugLauncher.WallpaperActivationArguments(profile));
    }

    [Fact]
    public void DirectLaunchDenialRetriesThroughWindowsPackageActivation()
    {
        const string executable = @"C:\Program Files\WindowsApps\OpenAI.Codex\app\ChatGPT.exe";
        const string profile = @"C:\Manager Data\WallpaperProfile";
        var pid = ChatGptDebugLauncher.LaunchWallpaper(executable, profile,
            _ => throw new Win32Exception(5), arguments =>
            {
                Assert.Equal(ChatGptDebugLauncher.WallpaperActivationArguments(profile), arguments);
                return 101;
            });

        Assert.Equal(101, pid);
    }

    [Fact]
    public void AmbiguousDirectLaunchFailureDoesNotStartASecondProcess()
    {
        Assert.Throws<InvalidOperationException>(() => ChatGptDebugLauncher.LaunchWallpaper(
            @"C:\WindowsApps\app\ChatGPT.exe", @"C:\Manager Data\WallpaperProfile",
            _ => throw new InvalidOperationException(),
            _ => throw new Exception("Unexpected package activation.")));
    }

    [Fact]
    public void WallpaperProfileRequiresAFreshAndValidDevToolsPortFile()
    {
        var profile = Directory.CreateTempSubdirectory();
        var path = Path.Combine(profile.FullName, "DevToolsActivePort");
        const string endpoint = "/devtools/browser/5c0317b9-2ac6-4df1-b0ca-a34da0bf7d84";
        try
        {
            File.WriteAllText(path, "43210\n" + endpoint);
            var launchTime = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(path, launchTime.AddMinutes(-1));
            Assert.Null(WallpaperDebugPort.Read(profile.FullName, launchTime));
            File.SetLastWriteTimeUtc(path, launchTime.AddSeconds(1));
            Assert.Equal(43210, WallpaperDebugPort.Read(profile.FullName, launchTime));

            File.WriteAllText(path, "43210\n/devtools/page/unverified");
            File.SetLastWriteTimeUtc(path, launchTime.AddSeconds(1));
            Assert.Null(WallpaperDebugPort.Read(profile.FullName, launchTime));
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedLaunchClearsItsMarkerOnlyWhenChatGptHasExited(bool chatGptRunning)
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState(chatGptRunning ? [DateTimeOffset.UtcNow] : [],
                    HasUnknownProcess: false)),
                () => throw new InvalidOperationException("A rejected launch must not reopen ChatGPT."));
            var activation = await session.ActivateWithRecoveryAsync(() =>
            {
                Assert.True(File.Exists(marker));
                throw new Win32Exception(5);
            }, TestContext.Current.CancellationToken);

            Assert.Null(activation);
            Assert.Equal(chatGptRunning, File.Exists(marker));
            Assert.Equal(chatGptRunning ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed, session.PortStatus);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void PetOverlayDoesNotMakeTheOfficialRendererAmbiguous()
    {
        const string json = """
            [
              {"type":"page","id":"pet","url":"app://-/index.html?initialRoute=%2Favatar-overlay","webSocketDebuggerUrl":"ws://127.0.0.1:43210/devtools/page/pet"},
              {"type":"page","id":"main","url":"app://-/index.html","webSocketDebuggerUrl":"ws://127.0.0.1:43210/devtools/page/main"}
            ]
            """;

        var page = LoopbackCdpConnection.FindPageEndpoint(Encoding.UTF8.GetBytes(json), "127.0.0.1:43210");

        Assert.Equal("ws://127.0.0.1:43210/devtools/page/main", page?.AbsoluteUri);
    }

    [Theory]
    [InlineData("app://-/index.html", true)]
    [InlineData("app://-/index.html?initialRoute=%2Fhome", true)]
    [InlineData("app://-/index.html?initialRoute=%2Favatar-overlay", false)]
    [InlineData("app://-/index.html?appearance=avatarOverlay&initialRoute=/avatar-overlay", false)]
    [InlineData("https://chatgpt.com/", false)]
    [InlineData("app://-/application-network", false)]
    [InlineData("app://-/detached-window.html", false)]
    [InlineData("app://fs/index.html", false)]
    [InlineData("app://-/broken/../index.html", false)]
    [InlineData("https://chatgpt.com:444/", false)]
    [InlineData("https://another.example/", false)]
    public void FindsOnlyTheBundledEntryPage(string page, bool allowed)
    {
        const string socket = "ws://127.0.0.1:43210/devtools/page/abc";
        var json = $$"""[{"type":"page","id":"abc","url":"{{page}}","webSocketDebuggerUrl":"{{socket}}"}]""";
        var endpoint = LoopbackCdpConnection.FindPageEndpoint(Encoding.UTF8.GetBytes(json), "127.0.0.1:43210");
        Assert.Equal(allowed ? socket : null, endpoint?.AbsoluteUri);
    }

    [Theory]
    [InlineData("ws://192.0.2.1:43210/devtools/page/abc")]
    [InlineData("ws://127.0.0.1:43211/devtools/page/abc")]
    [InlineData("ws://127.0.0.1:43210/devtools/page/xyz")]
    public void RejectsUnexpectedSocketForTheBundledEntryPage(string socket)
    {
        var json = $$"""[{"type":"page","id":"abc","url":"app://-/index.html","webSocketDebuggerUrl":"{{socket}}"}]""";
        Assert.Throws<InvalidDataException>(() => LoopbackCdpConnection.FindPageEndpoint(
            Encoding.UTF8.GetBytes(json), "127.0.0.1:43210"));
    }
}
