using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class LoopbackCdpConnectionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UsesOnlyTheBundledDocumentAndVerifiedWallpaperSurface()
    {
        await using var renderer = new Renderer();
        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #123; }"),
            wallpaperBytes: 1, Token));

        var surface = Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "Runtime.evaluate")
            .GetProperty("params");
        Assert.Equal(WallpaperStyle.SurfaceReadyExpression, surface.GetProperty("expression").GetString());
        Assert.Equal(7, surface.GetProperty("contextId").GetInt32());
        Assert.False(surface.GetProperty("allowUnsafeEvalBlockedByCSP").GetBoolean());
        var style = Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
        Assert.Equal("body { color: #123; }", style.GetProperty("params").GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WallpaperRequestPreservesBase64WithoutExpandingItsPlusSigns(bool jpeg)
    {
        await using var renderer = new Renderer();
        using var connection = await renderer.ConnectAsync(Token);
        using var image = new InMemoryRandomAccessStream();
        var codec = jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId;
        var encoder = await BitmapEncoder.CreateAsync(codec, image).AsTask(Token);
        var width = jpeg ? 128u : 1024u;
        var height = jpeg ? 96u : 1024u;
        var pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync().AsTask(Token);
        image.Seek(0);
        using var source = image.AsStreamForRead();
        var theme = await new SafeThemeArchiveImporter().ImportWallpaperAsync(source, "Wallpaper", Token);
        var base64 = Convert.ToBase64String(theme.WallpaperBytes.Span);
        var mime = jpeg ? "image/jpeg" : "image/png";
        var minimumBase64Length = jpeg ? 4 * 1024 : 3_000_000;
        Assert.True(base64.Length > minimumBase64Length, $"Unexpected {mime} base64 length: {base64.Length}.");
        Assert.Contains('+', base64);

        Assert.True(await connection.SetStyleAsync(writer => WallpaperStyle.WriteCss(theme, writer, Token),
            theme.WallpaperBytes.Length, Token));
        Assert.True(await connection.SetStyleAsync(writeStyle: null, wallpaperBytes: 0, Token));

        var styles = renderer.Requests.Where(entry => entry.GetProperty("method").GetString() == "CSS.setStyleSheetText")
            .Select(entry => entry.GetProperty("params")).ToArray();
        Assert.Collection(styles, applied =>
        {
            var text = applied.GetProperty("text");
            Assert.Contains($"url(\"data:{mime};base64,{base64}\")", text.GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain("\\u002B", text.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }, paused =>
        {
            Assert.Equal(styles[0].GetProperty("styleSheetId").GetString(), paused.GetProperty("styleSheetId").GetString());
            Assert.Equal("", paused.GetProperty("text").GetString());
        });
    }

    [Fact]
    public async Task TheTransparencyLayerUsesItsOwnStylesheet()
    {
        await using var renderer = new Renderer();
        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #123; }"),
            wallpaperBytes: 1, Token));
        Assert.True(await connection.SetTintAsync(writer => WallpaperStyle.WriteTint(60, writer), Token));
        Assert.Equal(WallpaperRenderStatus.Verified, await connection.VerifyTintAsync(60, Token));

        var creates = renderer.Requests.Where(request => request.GetProperty("method").GetString() == "CSS.createStyleSheet").ToArray();
        Assert.Equal(2, creates.Length);
        Assert.All(creates, request => Assert.True(request.GetProperty("params").GetProperty("force").GetBoolean()));
        var writes = renderer.Requests.Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
            .Select(request => request.GetProperty("params")).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.NotEqual(writes[0].GetProperty("styleSheetId").GetString(), writes[1].GetProperty("styleSheetId").GetString());
        Assert.Contains("--desktop-manager-wallpaper-tint: 40%;", writes[1].GetProperty("text").GetString(),
            StringComparison.Ordinal);
        var probe = renderer.Requests.Last().GetProperty("params");
        Assert.Equal(WallpaperStyle.TintExpression(60), probe.GetProperty("expression").GetString());

        // Restoring the appearance clears both stylesheets.
        Assert.True(await connection.SetStyleAsync(writeStyle: null, wallpaperBytes: 0, Token));
        Assert.True(await connection.SetTintAsync(writeTint: null, Token));
        var cleared = renderer.Requests.Last(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
            .GetProperty("params");
        Assert.Equal(writes[1].GetProperty("styleSheetId").GetString(), cleared.GetProperty("styleSheetId").GetString());
        Assert.Equal("", cleared.GetProperty("text").GetString());
    }

    [Fact]
    public async Task WaitsForTheBundledPageAfterTheDebugPortOpens()
    {
        await using var renderer = new Renderer(Renderer.DiscoveryResponse("[]"),
            Renderer.DiscoveryResponse("""[{"type":"page","url":"about:blank"}]"""));
        using var connection = await renderer.ConnectAsync(Token);

        await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #123; }"), wallpaperBytes: 1, Token);

        Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n[")]
    public async Task RetriesAnInterruptedDiscoveryResponse(string incompleteResponse)
    {
        await using var renderer = new Renderer(incompleteResponse);

        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(connection.IsOpen);
        Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.enable");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ConnectsToTheReplacementPageWhenStartupTargetsDisappear(int failedTargetCount)
    {
        var failedUpgrades = Enumerable.Range(1, failedTargetCount)
            .Select(index => ($"startup-{index}", HttpStatusCode.InternalServerError))
            .ToArray();
        await using var renderer = new Renderer(failedUpgrades);

        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(connection.IsOpen);
        Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "Page.getFrameTree");
    }

    [Fact]
    public async Task DoesNotRetryWhenTheDebuggerRejectsAccess()
    {
        await using var renderer = new Renderer([("startup", HttpStatusCode.Forbidden)]);

        await Assert.ThrowsAsync<WebSocketException>(() => renderer.ConnectAsync(Token));

        Assert.Empty(renderer.Requests);
    }

    [Fact]
    public async Task DoesNotReconnectToAPreviouslyFailedStartupTarget()
    {
        await using var renderer = new Renderer([
            ("startup", HttpStatusCode.InternalServerError),
            ("replacement", HttpStatusCode.InternalServerError),
            ("startup", HttpStatusCode.InternalServerError)
        ]);

        await Assert.ThrowsAsync<WebSocketException>(() => renderer.ConnectAsync(Token));

        Assert.Empty(renderer.Requests);
    }

    [Fact]
    public void SurfaceReadinessBackoffDoublesCapsAndClampsToDeadline()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), LoopbackCdpConnection.InitialSurfacePollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(500),
            LoopbackCdpConnection.GetNextSurfacePollInterval(LoopbackCdpConnection.InitialSurfacePollInterval));
        Assert.Equal(TimeSpan.FromSeconds(1),
            LoopbackCdpConnection.GetNextSurfacePollInterval(TimeSpan.FromMilliseconds(500)));
        Assert.Equal(TimeSpan.FromSeconds(1),
            LoopbackCdpConnection.GetNextSurfacePollInterval(TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromMilliseconds(75),
            LoopbackCdpConnection.GetSurfacePollDelay(TimeSpan.FromMilliseconds(75),
                LoopbackCdpConnection.InitialSurfacePollInterval));
        Assert.Equal(LoopbackCdpConnection.InitialSurfacePollInterval,
            LoopbackCdpConnection.GetSurfacePollDelay(TimeSpan.FromSeconds(1),
                LoopbackCdpConnection.InitialSurfacePollInterval));
    }

    [Fact]
    public async Task WaitsForTheWallpaperSurfaceAfterThePageOpens()
    {
        await using var renderer = new Renderer { SurfaceAppearsOnQuery = 2 };
        using var connection = await renderer.ConnectAsync(Token);

        var applied = await connection.SetStyleAsync(writer =>
        {
            Assert.Equal(2, renderer.Requests.Count(request => request.GetProperty("method").GetString() == "Runtime.evaluate"));
            writer.WriteStringValue("body { color: #123; }");
        }, wallpaperBytes: 1, Token);

        Assert.True(applied);
        Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
    }

    [Fact]
    public async Task ReportsTheRendererVerificationAfterAnAcknowledgedWrite()
    {
        await using var renderer = new Renderer { WallpaperStatus = "background-covered" };
        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("test"), wallpaperBytes: 1, Token));
        Assert.Equal(WallpaperRenderStatus.BackgroundCovered, await connection.VerifyWallpaperAsync(60, Token));

        Assert.Single(renderer.Requests, request => request.GetProperty("method").GetString() == "Page.createIsolatedWorld");
        var probe = renderer.Requests.Last().GetProperty("params");
        Assert.Equal(WallpaperStyle.VerifyExpression(60), probe.GetProperty("expression").GetString());
        Assert.True(probe.GetProperty("awaitPromise").GetBoolean());
    }

    [Fact]
    public async Task RechecksAWallpaperBrieflyCoveredDuringStartup()
    {
        await using var renderer = new Renderer { CoveredWallpaperQueries = 1 };
        using var connection = await renderer.ConnectAsync(Token);

        Assert.Equal(WallpaperRenderStatus.Verified, await connection.VerifyWallpaperAsync(30, Token));
        Assert.Equal(2, renderer.Requests.Count(request => request.GetProperty("method").GetString() == "Runtime.evaluate"));
    }

    [Fact]
    public async Task RechecksAWallpaperSurfaceMissingDuringRouteTransitionWithoutRewritingStyles()
    {
        await using var renderer = new Renderer { MissingSurfaceQueries = 1 };
        using var connection = await renderer.ConnectAsync(Token);

        Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("wallpaper"), wallpaperBytes: 0, Token));
        Assert.True(await connection.SetTintAsync(static writer => writer.WriteStringValue("tint"), Token));
        var styleWrites = renderer.Requests.Count(request =>
            request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
        Assert.Equal(2, styleWrites);

        Assert.Equal(WallpaperRenderStatus.Verified, await connection.VerifyWallpaperAsync(30, Token));

        Assert.Equal(2, renderer.Requests.Count(request => request.GetProperty("method").GetString() == "Runtime.evaluate"));
        Assert.Equal(styleWrites, renderer.Requests.Count(request =>
            request.GetProperty("method").GetString() == "CSS.setStyleSheetText"));
        Assert.Equal(2, renderer.Requests.Count(request =>
            request.GetProperty("method").GetString() == "CSS.createStyleSheet"));
    }

    [Theory]
    [InlineData("verified", true)]
    [InlineData("background-covered", false)]
    public async Task VerifyingTheAppliedWallpaperProbesItsTransparencyWithoutWritingStylesheets(string status,
        bool expected)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var renderer = new Renderer { WallpaperStatus = status };
            using var connection = await renderer.ConnectAsync(Token);
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"));
            Assert.True(session.AttachConnection(connection));

            Assert.Equal(expected, await session.VerifyAppliedWallpaperAsync(60, Token));

            var probes = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "Runtime.evaluate")
                .ToArray();
            Assert.NotEmpty(probes);
            Assert.All(probes, request =>
            {
                var parameters = request.GetProperty("params");
                Assert.Equal(WallpaperStyle.VerifyExpression(60), parameters.GetProperty("expression").GetString());
                Assert.True(parameters.GetProperty("awaitPromise").GetBoolean());
            });
            Assert.DoesNotContain(renderer.Requests, request =>
                request.GetProperty("method").GetString() is "CSS.createStyleSheet" or "CSS.setStyleSheetText");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("set-transparency")]
    [InlineData("verify-wallpaper")]
    public async Task LiveWallpaperOperationsKeepListenerOwnershipChecksOffTheCallerContext(string operation)
    {
        await using var renderer = new Renderer();
        var callerContext = new SynchronizationContext();
        var ownerChecks = 0;
        var callerContextOwnerChecks = 0;
        using var connection = await renderer.ConnectAsync(Token, () =>
        {
            // Renderer runs this callback immediately after the native listener-owner check on the same thread.
            Interlocked.Increment(ref ownerChecks);
            if (ReferenceEquals(SynchronizationContext.Current, callerContext))
                Interlocked.Increment(ref callerContextOwnerChecks);
            return true;
        });
        var stateDirectory = Path.Combine(Path.GetTempPath(), "ChatGPTDesktopManager.Tests", Guid.NewGuid().ToString("N"));
        using var session = new WindowsChatGptRendererSession(stateDirectory,
            Path.Combine(stateDirectory, "unused-dream-skin-state.json"));
        Assert.True(session.AttachConnection(connection));
        Interlocked.Exchange(ref ownerChecks, 0);
        Interlocked.Exchange(ref callerContextOwnerChecks, 0);

        Func<WindowsChatGptRendererSession, Task<bool>> invoke = operation switch
        {
            "set-transparency" => static async session =>
                await session.SetTransparencyAsync(60, Token).ConfigureAwait(false) == ThemeChangeResult.Completed,
            "verify-wallpaper" => static async session =>
                await session.VerifyAppliedWallpaperAsync(60, Token).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown live wallpaper operation.")
        };
        var previousContext = SynchronizationContext.Current;
        var invokedOnCallerContext = false;
        Task<bool> pending;
        SynchronizationContext.SetSynchronizationContext(callerContext);
        try
        {
            invokedOnCallerContext = ReferenceEquals(SynchronizationContext.Current, callerContext);
            pending = invoke(session);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        Assert.True(invokedOnCallerContext);
        Assert.Same(previousContext, SynchronizationContext.Current);
        Assert.True(await pending);
        Assert.True(Volatile.Read(ref ownerChecks) > 0, "The operation did not verify listener ownership.");
        Assert.Equal(0, Volatile.Read(ref callerContextOwnerChecks));
    }

    [Fact]
    public async Task RechecksTintWhenTheActiveRouteReturnsWithoutWritingStyles()
    {
        await using var renderer = new Renderer { MissingSurfaceQueries = 1 };
        using var connection = await renderer.ConnectAsync(Token);

        Assert.Equal(WallpaperRenderStatus.Verified, await connection.VerifyTintAsync(60, Token));

        var probes = renderer.Requests.Where(request => request.GetProperty("method").GetString() == "Runtime.evaluate");
        Assert.Equal(2, probes.Count());
        Assert.All(probes, request => Assert.Equal(WallpaperStyle.TintExpression(60),
            request.GetProperty("params").GetProperty("expression").GetString()));
        Assert.DoesNotContain(renderer.Requests, request =>
            request.GetProperty("method").GetString() is "CSS.createStyleSheet" or "CSS.setStyleSheetText");
    }

    [Fact]
    public async Task MissingPaletteSurfaceAlsoLeavesBothSheetsUntouched()
    {
        await using var renderer = new Renderer { SurfaceAppearsOnQuery = int.MaxValue };
        using var connection = await renderer.ConnectAsync(Token);
        Assert.False(await connection.SetStyleAsync(
            static _ => throw new InvalidOperationException("A missing surface should skip palette preparation."),
            wallpaperBytes: 0, Token, requireSurface: true));
        Assert.DoesNotContain(renderer.Requests, request =>
            request.GetProperty("method").GetString() is "CSS.createStyleSheet" or "CSS.setStyleSheetText");
        Assert.True(connection.IsOpen);
    }

    [Theory]
    [InlineData("verified", ThemeChangeResult.Completed)]
    [InlineData("background-covered", ThemeChangeResult.WallpaperNotRendered)]
    public async Task StandalonePaletteProbesComputedPaintWithoutAnImageOrTint(string status, ThemeChangeResult expected)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var renderer = new Renderer { WallpaperStatus = status };
            using var connection = await renderer.ConnectAsync(Token);
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"));
            Assert.True(session.AttachConnection(connection));
            var colors = ThemePalette.Tidepool;
            Assert.Equal(expected, await session.SetThemeAsync(ValidatedTheme.FromPalette(colors), 30, Token));
            var css = Assert.Single(renderer.Requests.Where(request =>
                    request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params").GetProperty("text").GetString()),
                text => !string.IsNullOrEmpty(text));
            Assert.Contains("radial-gradient(", css, StringComparison.Ordinal);
            Assert.DoesNotContain("data:image/", css, StringComparison.Ordinal);
            Assert.DoesNotContain("@property --desktop-manager-wallpaper-tint", css, StringComparison.Ordinal);
            var expressions = renderer.Requests.Where(request => request.GetProperty("method").GetString() == "Runtime.evaluate")
                .Select(request => request.GetProperty("params").GetProperty("expression").GetString()).ToArray();
            Assert.Contains(WallpaperStyle.SurfaceReadyExpression, expressions);
            Assert.Contains(WallpaperStyle.VerifyExpression(null, colors), expressions);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MissingWallpaperSurfaceLeavesTheStylesheetAlone()
    {
        await using var renderer = new Renderer { SurfaceAppearsOnQuery = int.MaxValue };
        using var connection = await renderer.ConnectAsync(Token);

        Assert.False(await connection.SetStyleAsync(
            static _ => throw new InvalidOperationException("A missing surface should skip stylesheet preparation."),
            wallpaperBytes: 1, Token));

        Assert.DoesNotContain(renderer.Requests, request =>
            request.GetProperty("method").GetString() is "CSS.createStyleSheet" or "CSS.setStyleSheetText");
        Assert.True(connection.IsOpen);
    }

    [Fact]
    public async Task ListenerOwnershipMustStillMatchAfterFormattingTheStylesheet()
    {
        await using var renderer = new Renderer();
        var ownerMatches = true;
        using var connection = await renderer.ConnectAsync(Token, () => ownerMatches);

        await Assert.ThrowsAsync<IOException>(() => connection.SetStyleAsync(writer =>
        {
            writer.WriteStringValue("body { color: #123; }");
            ownerMatches = false;
        }, wallpaperBytes: 0, Token));

        Assert.DoesNotContain(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
        Assert.False(connection.IsOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedSocketOrNewMainDocumentInvalidatesAnIdleSession(bool newDocument)
    {
        await using var renderer = new Renderer();
        using var connection = await renderer.ConnectAsync(Token);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionLost += (_, _) => disconnected.TrySetResult();

        if (newDocument)
            await renderer.NavigateAsync(Token);
        else
            await renderer.CloseAsync(Token);
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(3), Token);

        Assert.False(connection.IsOpen);
        Assert.Equal(newDocument ? "connection-document-changed" : "connection-socket-closed", connection.FailureActivity);
        await Assert.ThrowsAsync<InvalidDataException>(() => connection.SetStyleAsync(static writer => writer.WriteStringValue("test"),
            wallpaperBytes: 0, Token));
    }

    [Fact]
    public async Task UnexpectedReplyIdInvalidatesTheSession()
    {
        await using var renderer = new Renderer { DisplaceStyleReply = true };
        using var connection = await renderer.ConnectAsync(Token);

        await Assert.ThrowsAsync<InvalidDataException>(() => connection.SetStyleAsync(static writer => writer.WriteStringValue("test"),
            wallpaperBytes: 0, Token));

        Assert.False(connection.IsOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingBeforeTheStyleWriteKeepsTheSessionUsable(bool throwDuringEncoding)
    {
        await using var renderer = new Renderer();
        using var connection = await renderer.ConnectAsync(Token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.SetStyleAsync(writer =>
        {
            writer.WriteStringValue("body { color: #123; }");
            cancellation.Cancel();
            if (throwDuringEncoding)
                cancellation.Token.ThrowIfCancellationRequested();
        }, wallpaperBytes: 1, cancellation.Token));

        Assert.True(connection.IsOpen);
        Assert.DoesNotContain(renderer.Requests, request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText");
        Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #456; }"),
            wallpaperBytes: 1, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreCancellationBeforeOrDuringStyleClears(bool cancelBeforeClear)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
            await File.WriteAllTextAsync(marker, "", Token);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            await using var renderer = new Renderer
            {
                OnFirstEmptyStyleWrite = cancelBeforeClear ? null : cancellation.Cancel
            };
            using var connection = await renderer.ConnectAsync(Token);
            Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #123; }"),
                wallpaperBytes: 1, Token));
            Assert.True(await connection.SetTintAsync(writer => WallpaperStyle.WriteTint(60, writer), Token));
            var applied = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params"))
                .ToArray();
            Assert.Equal(2, applied.Length);
            Assert.NotEqual(applied[0].GetProperty("styleSheetId").GetString(),
                applied[1].GetProperty("styleSheetId").GetString());
            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([DateTimeOffset.UtcNow], HasUnknownProcess: false)),
                launch: (_, _, _) =>
                {
                    launches++;
                    return 0;
                });
            Assert.True(session.AttachConnection(connection));

            if (cancelBeforeClear)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RestoreAsync(cancellation.Token));
            }
            else
            {
                var result = await session.RestoreAsync(cancellation.Token);
                Assert.Equal(new RendererRestoreResult(true, CdpPortStatus.Open), result);
            }

            var writes = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params"))
                .ToArray();
            if (cancelBeforeClear)
            {
                Assert.Equal(2, writes.Length);
            }
            else
            {
                Assert.Equal(4, writes.Length);
                Assert.Equal(applied[0].GetProperty("styleSheetId").GetString(),
                    writes[2].GetProperty("styleSheetId").GetString());
                Assert.Equal("", writes[2].GetProperty("text").GetString());
                Assert.Equal(applied[1].GetProperty("styleSheetId").GetString(),
                    writes[3].GetProperty("styleSheetId").GetString());
                Assert.Equal("", writes[3].GetProperty("text").GetString());
            }
            Assert.True(cancellation.IsCancellationRequested);
            Assert.True(connection.IsOpen);
            Assert.Equal(CdpPortStatus.Open, session.PortStatus);
            Assert.True(File.Exists(marker));
            Assert.Equal(0, launches);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExitWithALockedRecordRetiresTheSessionWithoutWaitingForConnectionLoss()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
            await File.WriteAllTextAsync(marker, "pending", Token);
            await using var renderer = new Renderer();
            using var connection = await renderer.ConnectAsync(Token);
            var processes = new ChatGptProcessState([DateTimeOffset.UtcNow], false);
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused"), _ => Task.FromResult(processes),
                forceClose: _ => Assert.Fail("A normal exit must never request termination."));
            Assert.True(session.AttachConnection(connection));
            var service = new ThemeApplicationService(session);
            using var image = new MemoryStream(Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII="));
            var theme = await new SafeThemeArchiveImporter().ImportWallpaperAsync(image, "Wallpaper", Token);
            Assert.Equal(ThemeChangeResult.Completed, await service.ApplyAsync(theme, 30, Token));
            var writes = renderer.Requests.Count(r => r.GetProperty("method").GetString() == "CSS.setStyleSheetText");
            Assert.True(writes > 0);

            using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var blocked = await service.PrepareForExitAsync(() => session.PrepareForExitAsync(false));
                Assert.False(blocked.AppearanceRestored);
                Assert.True(connection.IsOpen);
                Assert.Equal(ThemeApplicationState.Applied, service.State);
                processes = new([], false);
                var exited = await service.PrepareForExitAsync(() => session.PrepareForExitAsync(false));
                Assert.True(exited.RecordCleanupFailed);
                Assert.False(connection.IsOpen);
                Assert.Equal(CdpPortStatus.ClosureUnconfirmed, service.PortStatus);
                Assert.Equal(ThemeApplicationState.NoTheme, service.State);
                Assert.True(service.RecordCleanupFailed);
                Assert.True(File.Exists(marker));
            }
            Assert.Equal(CdpPortStatus.Closed, (await service.RestoreOfficialAsync(Token)).PortStatus);
            Assert.False(service.RecordCleanupFailed);
            Assert.False(File.Exists(marker));
            Assert.Equal(writes, renderer.Requests.Count(r => r.GetProperty("method").GetString() == "CSS.setStyleSheetText"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RestoreContinuesAfterTheFirstStylesheetClearIsRejected()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var marker = Path.Combine(directory.FullName, "renderer-restart.pending");
            await File.WriteAllTextAsync(marker, "", Token);
            await using var renderer = new Renderer { RejectFirstEmptyStyleWrite = true };
            using var connection = await renderer.ConnectAsync(Token);
            Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("body { color: #123; }"),
                wallpaperBytes: 1, Token));
            Assert.True(await connection.SetTintAsync(writer => WallpaperStyle.WriteTint(60, writer), Token));
            var applied = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params"))
                .ToArray();
            Assert.Equal(2, applied.Length);

            var launches = 0;
            using var session = new WindowsChatGptRendererSession(directory.FullName,
                Path.Combine(directory.FullName, "unused-dream-skin-state.json"),
                _ => Task.FromResult(new ChatGptProcessState([DateTimeOffset.UtcNow], HasUnknownProcess: false)),
                launch: (_, _, _) =>
                {
                    launches++;
                    return 0;
                });
            Assert.True(session.AttachConnection(connection));

            var first = await session.RestoreAsync(Token);
            var firstConnectionOpen = connection.IsOpen;
            var firstMarkerExists = File.Exists(marker);
            var firstLaunches = launches;
            var firstWrites = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params"))
                .Skip(applied.Length)
                .ToArray();
            var second = await session.RestoreAsync(Token);
            var writes = renderer.Requests
                .Where(request => request.GetProperty("method").GetString() == "CSS.setStyleSheetText")
                .Select(request => request.GetProperty("params"))
                .ToArray();

            Assert.Equal(new RendererRestoreResult(false, CdpPortStatus.Open), first);
            Assert.True(firstConnectionOpen);
            Assert.True(firstMarkerExists);
            Assert.Equal(0, firstLaunches);
            Assert.Equal(2, firstWrites.Length);
            Assert.Equal(applied[0].GetProperty("styleSheetId").GetString(),
                firstWrites[0].GetProperty("styleSheetId").GetString());
            Assert.Equal("", firstWrites[0].GetProperty("text").GetString());
            Assert.Equal(applied[1].GetProperty("styleSheetId").GetString(),
                firstWrites[1].GetProperty("styleSheetId").GetString());
            Assert.Equal("", firstWrites[1].GetProperty("text").GetString());
            Assert.Equal(new RendererRestoreResult(true, CdpPortStatus.Open), second);
            Assert.Equal(6, writes.Length);
            Assert.Equal(applied[0].GetProperty("styleSheetId").GetString(),
                writes[4].GetProperty("styleSheetId").GetString());
            Assert.Equal("", writes[4].GetProperty("text").GetString());
            Assert.Equal(applied[1].GetProperty("styleSheetId").GetString(),
                writes[5].GetProperty("styleSheetId").GetString());
            Assert.Equal("", writes[5].GetProperty("text").GetString());
            Assert.True(connection.IsOpen);
            Assert.Equal(CdpPortStatus.Open, session.PortStatus);
            Assert.True(File.Exists(marker));
            Assert.Equal(0, launches);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ACommandTimeoutInvalidatesTheSession()
    {
        await using var renderer = new Renderer { DropStyleReply = true };
        using var connection = await renderer.ConnectAsync(Token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var write = connection.SetStyleAsync(static writer => writer.WriteStringValue("test"), wallpaperBytes: 0, limit.Token);
        await renderer.SuppressedStyle.Task.WaitAsync(TimeSpan.FromSeconds(3), Token);
        limit.CancelAfter(TimeSpan.FromMilliseconds(40));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
        Assert.False(connection.IsOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationEndsTheWaitForAStalledListenerCheck(bool afterWrite)
    {
        await using var renderer = new Renderer();
        var checkEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checksBeforeStall = 0;
        using var connection = await renderer.ConnectAsync(Token, () =>
        {
            if (Interlocked.Decrement(ref checksBeforeStall) == 0)
            {
                checkEntered.TrySetResult();
                releaseCheck.Task.GetAwaiter().GetResult();
            }
            return true;
        });
        await connection.SetStyleAsync(static writer => writer.WriteStringValue("original"), 0, Token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        // The frame check has two checks of its own before the stylesheet command starts.
        Interlocked.Exchange(ref checksBeforeStall, afterWrite ? 4 : 3);
        var write = Task.Run(() => connection.SetStyleAsync(static writer => writer.WriteStringValue("updated"),
            0, cancellation.Token), Token);
        try
        {
            await checkEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), Token);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => write.WaitAsync(TimeSpan.FromSeconds(2), Token));
            Assert.Equal(!afterWrite, connection.IsOpen);
            Assert.Equal(afterWrite ? 2 : 1, renderer.Requests.Count(request =>
                request.GetProperty("method").GetString() == "CSS.setStyleSheetText"));
        }
        finally
        {
            releaseCheck.TrySetResult();
            try { await write.WaitAsync(TimeSpan.FromSeconds(3), Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }

        if (!afterWrite)
            Assert.True(await connection.SetStyleAsync(static writer => writer.WriteStringValue("retried"), 0, Token));
    }

    private sealed class Renderer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly TaskCompletionSource<WebSocket> _socket = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _send = new(1);
        private readonly Task _serve;
        public IReadOnlyCollection<JsonElement> Requests => _requests;
        private readonly ConcurrentQueue<JsonElement> _requests = new();
        public bool DisplaceStyleReply { get; init; }
        public bool DropStyleReply { get; init; }
        public bool RejectFirstEmptyStyleWrite { get; init; }
        public int SurfaceAppearsOnQuery { get; init; } = 1;
        public string WallpaperStatus { get; init; } = "verified";
        public int CoveredWallpaperQueries { get; init; }
        public int MissingSurfaceQueries { get; init; }
        public TaskCompletionSource SuppressedStyle { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action? OnFirstEmptyStyleWrite { get; init; }

        public Renderer(params string[] startupResponses) : this([], startupResponses) { }

        public Renderer((string Target, HttpStatusCode Status)[] failedUpgrades, params string[] startupResponses)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serve = ServeAsync(startupResponses, failedUpgrades, _lifetime.Token);
        }

        private int Port { get; }

        public static string DiscoveryResponse(string targets) =>
            $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.ASCII.GetByteCount(targets)}\r\nConnection: close\r\n\r\n" + targets;

        public async Task<LoopbackCdpConnection> ConnectAsync(CancellationToken cancellationToken, Func<bool>? ownerMatches = null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            return await LoopbackCdpConnection.ConnectAsync(Port,
                () => VerifiedDebugListener.IsOwnedLoopbackListener(Port, Environment.ProcessId) && (ownerMatches?.Invoke() ?? true),
                limit.Token);
        }

        public async Task NavigateAsync(CancellationToken cancellationToken)
        {
            var ws = await _socket.Task.WaitAsync(cancellationToken);
            await SendAsync(ws, """{"method":"Page.frameNavigated","params":{"frame":{"url":"app://-/index.html","id":"main","loaderId":"updated"}}}""",
                cancellationToken);
        }

        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            var ws = await _socket.Task.WaitAsync(cancellationToken);
            await _send.WaitAsync(cancellationToken);
            try
            {
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cancellationToken);
            }
            finally
            {
                _send.Release();
            }
        }

        private async Task ServeAsync(string[] startupResponses, (string Target, HttpStatusCode Status)[] failedUpgrades,
            CancellationToken cancellationToken)
        {
            try
            {
                foreach (var response in startupResponses)
                    await SendDiscoveryAsync(response, cancellationToken);

                foreach (var (target, status) in failedUpgrades)
                {
                    await SendDiscoveryAsync(BundledDiscoveryResponse(target), cancellationToken);
                    using var rejected = await _listener.AcceptTcpClientAsync(cancellationToken);
                    await using var http = rejected.GetStream();
                    var header = await ReadHeadersAsync(http, cancellationToken);
                    Assert.StartsWith($"GET /devtools/page/{target} HTTP/1.1", header);
                    await http.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {(int)status} {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellationToken);
                }

                await SendDiscoveryAsync(BundledDiscoveryResponse("test"), cancellationToken);
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                await using var connection = client.GetStream();
                var upgrade = await ReadHeadersAsync(connection, cancellationToken);
                Assert.StartsWith("GET /devtools/page/test HTTP/1.1", upgrade);
                var keyHeader = upgrade.Split("\r\n").Single(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase));
                var key = keyHeader[(keyHeader.IndexOf(':') + 1)..].Trim();
                // RFC 6455 specifies SHA-1 for the WebSocket upgrade response.
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await connection.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n"
                    + "Connection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), cancellationToken);

                using var ws = WebSocket.CreateFromStream(connection, isServer: true, subProtocol: null,
                    keepAliveInterval: Timeout.InfiniteTimeSpan);
                _socket.SetResult(ws);
                var buffer = new ArrayBufferWriter<byte>(4096);
                var surfaceQueries = 0;
                var wallpaperQueries = 0;
                var styleSheets = 0;
                var emptyStyleWrites = 0;
                while (!cancellationToken.IsCancellationRequested)
                {
                    buffer.Clear();
                    ValueWebSocketReceiveResult packet;
                    do
                    {
                        packet = await ws.ReceiveAsync(buffer.GetMemory(4096), cancellationToken);
                        if (packet.MessageType == WebSocketMessageType.Close)
                            return;
                        buffer.Advance(packet.Count);
                    } while (!packet.EndOfMessage);

                    using var json = JsonDocument.Parse(buffer.WrittenMemory);
                    var request = json.RootElement;
                    _requests.Enqueue(request.Clone());
                    var method = request.GetProperty("method").GetString();
                    var id = request.GetProperty("id").GetInt32();
                    var firstEmptyStyleWrite = method == "CSS.setStyleSheetText"
                        && request.GetProperty("params").GetProperty("text").GetString() == ""
                        && emptyStyleWrites++ == 0;
                    if (firstEmptyStyleWrite)
                        OnFirstEmptyStyleWrite?.Invoke();
                    if (firstEmptyStyleWrite && RejectFirstEmptyStyleWrite)
                    {
                        await SendAsync(ws, JsonSerializer.Serialize(new
                        {
                            id,
                            error = new { code = -32000, message = "Stylesheet clear rejected." }
                        }), cancellationToken);
                        continue;
                    }
                    if (method == "CSS.setStyleSheetText" && DropStyleReply)
                    {
                        SuppressedStyle.TrySetResult();
                        continue;
                    }

                    var response = method switch
                    {
                        "Page.getFrameTree" => """{"frameTree":{"frame":{"url":"app://-/index.html","id":"main","loaderId":"original"}}}""",
                        "Page.createIsolatedWorld" => """{"executionContextId":7}""",
                        "Runtime.evaluate" when request.GetProperty("params").GetProperty("awaitPromise").GetBoolean() =>
                            JsonSerializer.Serialize(new { result = new
                                {
                                    value = ++wallpaperQueries <= MissingSurfaceQueries ? "surface-missing"
                                        : wallpaperQueries <= MissingSurfaceQueries + CoveredWallpaperQueries ? "background-covered"
                                        : WallpaperStatus
                                } }),
                        "Runtime.evaluate" => JsonSerializer.Serialize(new { result = new { value = ++surfaceQueries >= SurfaceAppearsOnQuery } }),
                        "CSS.createStyleSheet" => JsonSerializer.Serialize(new { styleSheetId = CreateStyleSheet(request, ref styleSheets) }),
                        _ => "{}"
                    };
                    if (method == "CSS.setStyleSheetText" && DisplaceStyleReply)
                        id++;
                    await SendAsync(ws, $$"""{"id":{{id}},"result":{{response}}}""", cancellationToken);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException
                || cancellationToken.IsCancellationRequested && error is SocketException or ObjectDisposedException)
            {
                // The client may close without an orderly WebSocket handshake in failure tests.
            }
        }

        private static string CreateStyleSheet(JsonElement request, ref int styleSheets)
        {
            var parameters = request.GetProperty("params");
            var force = parameters.TryGetProperty("force", out var value) && value.GetBoolean();
            // Chromium returns its existing inspector stylesheet unless creation is forced.
            if (styleSheets == 0 || force)
                styleSheets++;
            return "style" + styleSheets;
        }

        private string BundledDiscoveryResponse(string target) =>
            DiscoveryResponse($$"""[{"id":"{{target}}","type":"page","url":"app://-/index.html","webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/page/{{target}}"}]""");

        private async Task SendDiscoveryAsync(string response, CancellationToken cancellationToken)
        {
            using var discovery = await _listener.AcceptTcpClientAsync(cancellationToken);
            await using var http = discovery.GetStream();
            var header = await ReadHeadersAsync(http, cancellationToken);
            Assert.StartsWith("GET /json/list HTTP/1.1", header);
            await http.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken);
        }

        private static async Task<string> ReadHeadersAsync(Stream stream, CancellationToken cancellationToken)
        {
            var header = new StringBuilder();
            var data = new byte[1];
            while (header.Length < 8192 && await stream.ReadAsync(data, cancellationToken) == 1)
            {
                header.Append((char)data[0]);
                if (header.Length >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n')
                    return header.ToString();
            }
            throw new InvalidDataException("The fixture did not receive complete HTTP headers.");
        }

        private async Task SendAsync(WebSocket socket, string message, CancellationToken cancellationToken)
        {
            await _send.WaitAsync(cancellationToken);
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(message).AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
            }
            finally
            {
                _send.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _lifetime.CancelAsync();
            _listener.Stop();
            await _serve;
            _lifetime.Dispose();
            _send.Dispose();
        }
    }
}
