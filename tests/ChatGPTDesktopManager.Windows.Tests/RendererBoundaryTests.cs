using System.ComponentModel;
using System.Text;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class RendererBoundaryTests
{
    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public async Task ManagerExitRequiresConfirmedProcessExit(bool force, bool running, bool unknown, bool canExit)
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            File.WriteAllText(marker, "pending");
            var closed = new List<string>();
            const string path = @"C:\WindowsApps\app\ChatGPT.exe";
            using var session = new WindowsChatGptRendererSession(directory.FullName, Path.Combine(directory.FullName, "unused"),
                _ => Task.FromResult(new ChatGptProcessState(running && closed.Count == 0 ? [DateTimeOffset.UtcNow] : [], unknown)),
                findOfficialExecutable: requireStore => requireStore ? path : null,
                forceClose: closed.Add);

            var result = await session.PrepareForExitAsync(force);

            Assert.Equal(force && running ? [path] : Array.Empty<string>(), closed);
            Assert.Equal(canExit, result.PortStatus == CdpPortStatus.Closed);
            Assert.Equal(result.PortStatus, session.PortStatus);
            Assert.Equal(!canExit, File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ForceExitCannotTerminateWithoutVerifiedPackageOrActiveRecovery()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            var reads = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName, Path.Combine(directory.FullName, "unused"),
                _ => Task.FromResult(++reads == 1 ? new ChatGptProcessState([DateTimeOffset.UtcNow], false) :
                    new ChatGptProcessState([], true)),
                findOfficialExecutable: _ => null,
                forceClose: _ => Assert.Fail("Cannot terminate an unverified process."));

            Assert.Equal(CdpPortStatus.Closed, (await session.PrepareForExitAsync(true)).PortStatus);
            Assert.Equal(0, reads);
            File.WriteAllText(marker, "pending");
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, (await session.PrepareForExitAsync(true)).PortStatus);
            Assert.True(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(processes),
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Restore must not launch ChatGPT.");
                });
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);

            File.Delete(marker);
            if (removeDirectory)
                directory.Delete();

            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);
            var cancellationToken = TestContext.Current.CancellationToken;
            var pending = await session.RestoreAsync(cancellationToken);
            Assert.False(pending.AppearanceRestored);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, pending.PortStatus);
            processes = new([], HasUnknownProcess: true);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, (await session.RestoreAsync(cancellationToken)).PortStatus);
            processes = new([], HasUnknownProcess: false);
            var restored = await session.RestoreAsync(cancellationToken);
            Assert.True(restored.AppearanceRestored);
            Assert.Equal(CdpPortStatus.Closed, restored.PortStatus);
            Assert.Equal(CdpPortStatus.Closed, session.PortStatus);
            Assert.Equal(0, launches);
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
    public async Task RestoreCanRetryAfterARecoveryFileLockWithoutRelaunching()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            File.WriteAllText(marker, "pending");
            var launches = 0;
            var recoveryStates = new List<CdpPortStatus>();
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([], HasUnknownProcess: false)),
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Restore must not launch ChatGPT.");
                });
            session.RecoveryStateChanged += (_, _) =>
            {
                Assert.False(File.Exists(marker));
                recoveryStates.Add(session.PortStatus);
            };
            var cancellationToken = TestContext.Current.CancellationToken;

            using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var blocked = await session.RestoreAsync(cancellationToken);
                Assert.True(blocked.AppearanceRestored);
                Assert.True(blocked.RecordCleanupFailed);
                Assert.Equal(CdpPortStatus.ClosureUnconfirmed, blocked.PortStatus);
                Assert.Equal(CdpPortStatus.ClosureUnconfirmed, session.PortStatus);
                Assert.True(File.Exists(marker));
                Assert.Empty(recoveryStates);
            }

            var restored = await session.RestoreAsync(cancellationToken);
            Assert.True(restored.AppearanceRestored);
            Assert.False(restored.RecordCleanupFailed);
            Assert.Equal(CdpPortStatus.Closed, restored.PortStatus);
            Assert.False(File.Exists(marker));
            Assert.Equal(new[] { CdpPortStatus.Closed }, recoveryStates);
            Assert.Equal(0, launches);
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
    public void DirectLaunchDenialDoesNotActivateAfterProcessStateChanges()
    {
        var activated = false;

        Assert.Throws<InvalidOperationException>(() => ChatGptDebugLauncher.LaunchWallpaper(
            @"C:\WindowsApps\app\ChatGPT.exe", @"C:\Manager Data\WallpaperProfile",
            _ => throw new Win32Exception(5),
            _ =>
            {
                activated = true;
                return 101;
            },
            canActivate: () => false));
        Assert.False(activated);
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
            var recoveryStates = new List<CdpPortStatus>();
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState(chatGptRunning ? [DateTimeOffset.UtcNow] : [],
                    HasUnknownProcess: false)));
            session.RecoveryStateChanged += (_, _) => recoveryStates.Add(session.PortStatus);
            var attempts = 0;
            var activation = await session.ActivateWithRecoveryAsync(() =>
            {
                attempts++;
                Assert.True(File.Exists(marker));
                Assert.Equal(new[] { CdpPortStatus.ClosureUnconfirmed }, recoveryStates);
                throw new Win32Exception(5);
            }, TestContext.Current.CancellationToken);

            Assert.Null(activation);
            Assert.Equal(1, attempts);
            Assert.Equal(chatGptRunning, File.Exists(marker));
            Assert.Equal(chatGptRunning ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed, session.PortStatus);
            Assert.Equal(chatGptRunning
                ? new[] { CdpPortStatus.ClosureUnconfirmed }
                : new[] { CdpPortStatus.ClosureUnconfirmed, CdpPortStatus.Closed }, recoveryStates);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void WallpaperApplyTimeoutPreservesTransferBudgetAfterSurfaceReadiness()
    {
        Assert.Equal(LoopbackCdpConnection.WallpaperSurfaceTimeout + TimeSpan.FromSeconds(17),
            WindowsChatGptRendererSession.GetThemeTimeout(wallpaperBytes: 1));
        Assert.Equal(TimeSpan.FromSeconds(5), WindowsChatGptRendererSession.GetThemeTimeout(wallpaperBytes: 0));
    }

    [Fact]
    public async Task CancellingStartupDiscardsALateListenerProbe()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = WindowsChatGptRendererSession.WaitForVerifiedListenerAsync(() =>
        {
            probeStarted.TrySetResult();
            finishProbe.Task.GetAwaiter().GetResult();
            return 43210;
        }, () => false, cancellation.Token);

        try
        {
            await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => waiting.WaitAsync(TimeSpan.FromSeconds(3), token));
        }
        finally
        {
            finishProbe.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingEnableAfterTheWarningSkipsLaunch(bool chatGptRunning)
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            var warned = false;
            var launches = 0;
            using var renderer = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState(warned && chatGptRunning ? [DateTimeOffset.UtcNow] : [],
                    HasUnknownProcess: false)),
                findOfficialExecutable: _ => @"C:\WindowsApps\app\ChatGPT.exe",
                launch: (_, _, _) =>
                {
                    launches++;
                    return int.MaxValue;
                });
            renderer.RecoveryStateChanged += (_, _) =>
            {
                if (renderer.PortStatus == CdpPortStatus.ClosureUnconfirmed)
                {
                    warned = true;
                    cancellation.Cancel();
                }
            };
            var service = new ThemeApplicationService(renderer);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StartAsync(true, cancellation.Token));

            Assert.True(warned);
            Assert.Equal(0, launches);
            Assert.Equal(chatGptRunning, File.Exists(marker));
            Assert.Equal(chatGptRunning ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed, service.PortStatus);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CancellingDuringActivationKeepsTheRecoveryRecord()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            using var renderer = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([], HasUnknownProcess: false)));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.ActivateWithRecoveryAsync(() =>
            {
                cancellation.Cancel();
                return int.MaxValue;
            }, cancellation.Token));

            Assert.True(File.Exists(marker));
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, renderer.PortStatus);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StartupClosedApplyAndRestoreDoNotLaunchChatGpt()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([], HasUnknownProcess: false)),
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Appearance operations must not launch ChatGPT.");
                });
            var cancellationToken = TestContext.Current.CancellationToken;

            Assert.Equal(CdpPortStatus.Closed, session.PortStatus);
            Assert.Equal(ThemeChangeResult.Failed, await session.SetThemeAsync(null, 0, cancellationToken));
            Assert.Equal(ThemeChangeResult.Failed, await session.SetTransparencyAsync(0, cancellationToken));
            Assert.Equal(new RendererRestoreResult(true, CdpPortStatus.Closed),
                await session.RestoreAsync(cancellationToken));
            Assert.Equal(0, launches);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task EnableDoesNotLaunchUntilEveryChatGptProcessIsConfirmedExited(bool running, bool unknown)
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            var resolutions = 0;
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState(running ? [DateTimeOffset.UtcNow] : [], unknown)),
                findOfficialExecutable: _ =>
                {
                    resolutions++;
                    return @"C:\WindowsApps\app\ChatGPT.exe";
                },
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Enable must not launch an unconfirmed process state.");
                });

            var result = await session.StartAsync(TestContext.Current.CancellationToken, useWallpaperProfile: true);

            Assert.Equal(new RendererConnectionResult(CdpCapability.AppMustExit, CdpPortStatus.Closed), result);
            Assert.Equal(0, resolutions);
            Assert.Equal(0, launches);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EnableRechecksProcessExitImmediatelyBeforeLaunch()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            var reads = 0;
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(++reads == 1
                    ? new ChatGptProcessState([], HasUnknownProcess: false)
                    : new ChatGptProcessState([DateTimeOffset.UtcNow], HasUnknownProcess: false)),
                findOfficialExecutable: _ => @"C:\WindowsApps\app\ChatGPT.exe",
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Enable must recheck process exit before launch.");
                });

            var result = await session.StartAsync(TestContext.Current.CancellationToken, useWallpaperProfile: true);

            Assert.Equal(new RendererConnectionResult(CdpCapability.AppMustExit, CdpPortStatus.Closed), result);
            Assert.Equal(2, reads);
            Assert.Equal(0, launches);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FailedEnableDoesNotRetryOrRelaunch()
    {
        var directory = Directory.CreateTempSubdirectory();
        var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
        try
        {
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([], HasUnknownProcess: false)),
                findOfficialExecutable: _ => @"C:\WindowsApps\app\ChatGPT.exe",
                launch: (_, _, _) =>
                {
                    launches++;
                    throw new InvalidOperationException("Injected launch failure.");
                });

            var result = await session.StartAsync(TestContext.Current.CancellationToken, useWallpaperProfile: true);

            Assert.Equal(CdpCapability.AppActivationFailed, result.Capability);
            Assert.Equal(CdpPortStatus.ClosureUnconfirmed, result.PortStatus);
            Assert.Equal(1, launches);
            Assert.True(File.Exists(marker));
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
