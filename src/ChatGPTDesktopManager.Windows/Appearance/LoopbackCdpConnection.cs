using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Encodings.Web;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal enum WallpaperRenderStatus { Verified, SurfaceMissing, BackgroundMissing, BackgroundCovered, ImageUnavailable }

internal sealed class LoopbackCdpConnection : IDisposable
{
    private const int MaximumReplyBytes = 128 * 1024;
    internal static readonly TimeSpan WallpaperSurfaceTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan InitialSurfacePollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaximumSurfacePollInterval = TimeSpan.FromSeconds(1);
    private const string BundledOrigin = "app://-";
    private const string BundledRenderer = BundledOrigin + "/index.html";

    private readonly ClientWebSocket _socket;
    private readonly HttpMessageInvoker _transport;
    private readonly Func<bool> _ownerMatches;
    private DocumentFrame? _frame;
    private string? _styleSheet;
    private string? _tintSheet;
    private int? _wallpaperContextId;
    private PendingCommand? _pending;
    private ConnectionFailure? _failure;
    private int _id;
    private int _disposed;

    private sealed record DocumentFrame(string Id, string LoaderId);
    private sealed record ConnectionFailure(Exception Error, string Activity);
    private sealed record PendingCommand(int Id)
    {
        public TaskCompletionSource<JsonElement> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private LoopbackCdpConnection(ClientWebSocket socket, HttpMessageInvoker transport, Func<bool> ownerMatches)
    {
        _socket = socket;
        _transport = transport;
        _ownerMatches = ownerMatches;
        _ = ReceiveAsync();
    }

    internal event EventHandler? ConnectionLost;

    internal bool IsOpen => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _failure) is null
        && _socket.State == WebSocketState.Open;
    internal string? FailureActivity => Volatile.Read(ref _failure)?.Activity;

    public static async Task<LoopbackCdpConnection> ConnectAsync(int port, Func<bool> ownerMatches,
        CancellationToken cancellationToken)
    {
        var authority = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        var endpoint = await WaitForPageEndpointAsync(authority, ownerMatches, cancellationToken)
            .ConfigureAwait(false);
        var socket = CreateSocket();
        var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        LoopbackCdpConnection? connection = null;
        try
        {
            HashSet<Uri>? failedTargets = null;
            while (true)
            {
                await RequireOwnerAsync(ownerMatches, cancellationToken).ConfigureAwait(false);
                try
                {
                    await socket.ConnectAsync(endpoint, transport, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (WebSocketException) when (socket.HttpStatusCode == HttpStatusCode.InternalServerError)
                {
                    // Chromium returns HTTP 500 when the discovered page target has disappeared.
                    failedTargets ??= [];
                    failedTargets.Add(endpoint);
                    var replacement = await WaitForPageEndpointAsync(authority, ownerMatches, cancellationToken)
                        .ConfigureAwait(false);
                    if (failedTargets.Contains(replacement))
                        throw;

                    endpoint = replacement;
                    socket.Dispose();
                    socket = CreateSocket();
                }
            }

            connection = new LoopbackCdpConnection(socket, transport, ownerMatches);
            await connection.InitializeAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            if (connection is not null)
            {
                connection.Dispose();
            }
            else
            {
                socket.Dispose();
                transport.Dispose();
            }
            throw;
        }
    }

    private static ClientWebSocket CreateSocket()
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan;
        socket.Options.CollectHttpResponseDetails = true;
        return socket;
    }

    private static async Task<Uri> WaitForPageEndpointAsync(string authority, Func<bool> ownerMatches,
        CancellationToken cancellationToken)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var discoveryUrl = "http://" + authority + "/json/list";
        var targetList = new byte[MaximumReplyBytes + 1];
        while (true)
        {
            await RequireOwnerAsync(ownerMatches, cancellationToken).ConfigureAwait(false);
            try
            {
                using var response = await http.GetAsync(discoveryUrl,
                    HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaximumReplyBytes)
                    throw new InvalidDataException("The renderer target list was rejected.");

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var size = await stream.ReadAtLeastAsync(targetList, targetList.Length, false, cancellationToken)
                    .ConfigureAwait(false);
                if (size == targetList.Length)
                    throw new InvalidDataException("The renderer target list exceeded the size limit.");

                if (FindPageEndpoint(targetList.AsMemory(0, size), authority) is { } endpoint)
                    return endpoint;
            }
            catch (Exception error) when (error is HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded }
                or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded })
            {
                // Recheck the listener before retrying an interrupted response within the startup deadline.
            }

            // Electron can open the debug listener before the bundled page has navigated.
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static Uri? FindPageEndpoint(ReadOnlyMemory<byte> data, string authority)
    {
        using var list = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
        if (list.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid renderer target list.");

        Uri? endpoint = null;
        foreach (var target in list.RootElement.EnumerateArray())
        {
            if (target.GetProperty("type").GetString() != "page" || !IsBundledRenderer(target.GetProperty("url").GetString()))
                continue;
            var id = target.GetProperty("id").GetString();
            if (id is null || id.Length is < 1 or > 64 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new InvalidDataException("Invalid renderer target identifier.");

            var allowed = "ws://" + authority + "/devtools/page/" + id;
            if (endpoint is not null || target.GetProperty("webSocketDebuggerUrl").GetString() != allowed)
                throw new InvalidDataException("Ambiguous or unexpected renderer endpoint.");
            endpoint = new Uri(allowed);
        }
        return endpoint;
    }

    private static bool IsBundledRenderer(string? url)
    {
        if (url is null || !url.StartsWith(BundledRenderer, StringComparison.Ordinal)
            || (url.Length > BundledRenderer.Length && url[BundledRenderer.Length] is not ('?' or '#'))
            || !Uri.TryCreate(url, UriKind.Absolute, out var page))
            return false;

        // The pet overlay loads the same entry document in its own transparent window.
        return page.Query.Length == 0 || !page.Query[1..].Split('&').Any(parameter =>
            Uri.UnescapeDataString(parameter) is "initialRoute=/avatar-overlay" or "appearance=avatarOverlay");
    }

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await SendAsync("Page.enable", null, cancellationToken).ConfigureAwait(false);
        var frame = await ReadMainFrameAsync(cancellationToken).ConfigureAwait(false);
        if (!IsBundledRenderer(frame.GetProperty("url").GetString()))
            throw new InvalidDataException("The renderer entry document changed.");

        Volatile.Write(ref _frame, GetDocument(frame));
        await SendAsync("DOM.enable", null, cancellationToken).ConfigureAwait(false);
        await SendAsync("CSS.enable", null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SetStyleAsync(Action<Utf8JsonWriter>? writeStyle, int wallpaperBytes, CancellationToken cancellationToken,
        bool requireSurface = false)
    {
        if ((wallpaperBytes > 0 || requireSurface) && !await WaitForMainSurfaceAsync(cancellationToken).ConfigureAwait(false))
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        await VerifyDocumentAsync(cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref _styleSheet) is null && writeStyle is null)
            return true;

        var styleSheet = await EnsureStyleSheetAsync(Volatile.Read(ref _styleSheet), cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _styleSheet, styleSheet);
        await SendRequestAsync(id => WriteStyleRequest(id, styleSheet, writeStyle, wallpaperBytes, requireSurface), cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Writes the small stylesheet that holds the transparency layer, so a transparency change never
    /// repeats the wallpaper transfer.
    /// </summary>
    public async Task<bool> SetTintAsync(Action<Utf8JsonWriter>? writeTint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await VerifyDocumentAsync(cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref _tintSheet) is null && writeTint is null)
            return true;

        var tintSheet = await EnsureStyleSheetAsync(Volatile.Read(ref _tintSheet), cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _tintSheet, tintSheet);
        await SendRequestAsync(id => WriteStyleRequest(id, tintSheet, writeTint, 0), cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    private async Task<string> EnsureStyleSheetAsync(string? current, CancellationToken cancellationToken)
    {
        if (current is { } existing)
            return existing;

        // Chromium reuses the frame's inspector stylesheet unless creation is forced. The tint must not
        // overwrite the wallpaper stylesheet that was written immediately before it.
        var result = await SendAsync("CSS.createStyleSheet", new { frameId = _frame!.Id, force = true }, cancellationToken)
            .ConfigureAwait(false);
        return result.GetProperty("styleSheetId").GetString()
            ?? throw new InvalidDataException("No stylesheet was created.");
    }

    internal static ReadOnlyMemory<byte> WriteStyleRequest(int id, string styleSheetId,
        Action<Utf8JsonWriter>? writeStyle, int wallpaperBytes, bool requireSurface = false)
    {
        // Reserve room for the structural rules and up to 8 KiB of user CSS after JSON escaping.
        var buffer = wallpaperBytes > 0 || requireSurface
            ? new ArrayBufferWriter<byte>(checked(Base64.GetMaxEncodedToUtf8Length(wallpaperBytes) + 52 * 1024))
            : new ArrayBufferWriter<byte>();
        // The debugger reads this as UTF-8 JSON over WebSocket. Base64 characters can go on the wire unchanged.
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", id);
            writer.WriteString("method", "CSS.setStyleSheetText");
            writer.WriteStartObject("params");
            writer.WriteString("styleSheetId", styleSheetId);
            writer.WritePropertyName("text");
            if (writeStyle is null)
                writer.WriteStringValue("");
            else
                writeStyle(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.WrittenMemory;
    }

    private async Task<bool> WaitForMainSurfaceAsync(CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        var pollInterval = InitialSurfacePollInterval;
        while (true)
        {
            var ready = await EvaluateWallpaperAsync(WallpaperStyle.SurfaceReadyExpression, false, cancellationToken)
                .ConfigureAwait(false);
            if (ready.GetBoolean())
                return true;
            // The bundled document can still be showing its startup screen.
            var remaining = WallpaperSurfaceTimeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
                return false;
            await Task.Delay(GetSurfacePollDelay(remaining, pollInterval), cancellationToken).ConfigureAwait(false);
            pollInterval = GetNextSurfacePollInterval(pollInterval);
        }
    }

    internal static TimeSpan GetSurfacePollDelay(TimeSpan remaining, TimeSpan pollInterval) =>
        remaining < pollInterval ? remaining : pollInterval;

    internal static TimeSpan GetNextSurfacePollInterval(TimeSpan pollInterval) =>
        TimeSpan.FromMilliseconds(Math.Min(2 * pollInterval.TotalMilliseconds,
            MaximumSurfacePollInterval.TotalMilliseconds));

    internal Task<WallpaperRenderStatus> VerifyWallpaperAsync(int? transparency, CancellationToken cancellationToken,
        ThemePalette? palette = null) =>
        VerifyWallpaperPaintAsync(WallpaperStyle.VerifyExpression(transparency, palette), retryCovered: true, cancellationToken);

    /// <summary>Confirms the current tint without decoding the wallpaper or probing structural layers again.</summary>
    internal Task<WallpaperRenderStatus> VerifyTintAsync(int transparency, CancellationToken cancellationToken) =>
        VerifyWallpaperPaintAsync(WallpaperStyle.TintExpression(transparency), retryCovered: false, cancellationToken);

    private async Task<WallpaperRenderStatus> VerifyWallpaperPaintAsync(string expression, bool retryCovered,
        CancellationToken cancellationToken)
    {
        var settleLimit = TimeSpan.FromMilliseconds(750);
        var retryDelay = TimeSpan.FromMilliseconds(100);
        var settling = Stopwatch.StartNew();
        while (true)
        {
            await VerifyDocumentAsync(cancellationToken).ConfigureAwait(false);
            var value = await EvaluateWallpaperAsync(expression, true, cancellationToken)
                .ConfigureAwait(false);
            var status = MapRenderStatus(value);
            // A startup or route transition can briefly cover the wallpaper or remove the active main surface.
            var retry = status == WallpaperRenderStatus.SurfaceMissing
                || (retryCovered && status == WallpaperRenderStatus.BackgroundCovered);
            var remaining = settleLimit - settling.Elapsed;
            if (!retry || remaining <= TimeSpan.Zero)
                return status;
            await Task.Delay(remaining < retryDelay ? remaining : retryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static WallpaperRenderStatus MapRenderStatus(JsonElement value) => value.GetString() switch
    {
        "verified" => WallpaperRenderStatus.Verified,
        "surface-missing" => WallpaperRenderStatus.SurfaceMissing,
        "background-missing" => WallpaperRenderStatus.BackgroundMissing,
        "background-covered" => WallpaperRenderStatus.BackgroundCovered,
        "image-unavailable" => WallpaperRenderStatus.ImageUnavailable,
        _ => throw new InvalidDataException("The wallpaper verification result was invalid.")
    };

    private async Task<JsonElement> EvaluateWallpaperAsync(string expression, bool awaitPromise, CancellationToken cancellationToken)
    {
        if (_wallpaperContextId is null)
        {
            await VerifyDocumentAsync(cancellationToken).ConfigureAwait(false);
            var world = await SendAsync("Page.createIsolatedWorld", new { frameId = _frame!.Id, worldName = "desktop-manager-wallpaper" },
                cancellationToken).ConfigureAwait(false);
            _wallpaperContextId = world.GetProperty("executionContextId").GetInt32();
        }

        // The fixed probes return only a boolean or render status from the verified document.
        var result = await SendAsync("Runtime.evaluate", new
        {
            expression,
            contextId = _wallpaperContextId.Value,
            awaitPromise,
            returnByValue = true,
            allowUnsafeEvalBlockedByCSP = false,
            silent = true
        }, cancellationToken).ConfigureAwait(false);
        if (result.TryGetProperty("exceptionDetails", out _))
            throw new InvalidDataException("The wallpaper verification probe failed.");
        return result.GetProperty("result").GetProperty("value");
    }

    private async Task VerifyDocumentAsync(CancellationToken cancellationToken)
    {
        var frame = await ReadMainFrameAsync(cancellationToken).ConfigureAwait(false);
        if (GetDocument(frame) == Volatile.Read(ref _frame) && IsBundledOrigin(frame.GetProperty("url").GetString()))
            return;

        var error = new InvalidDataException("The official renderer document changed.");
        Fail(error, "connection-document-changed");
        throw error;
    }

    private async Task<JsonElement> ReadMainFrameAsync(CancellationToken cancellationToken)
    {
        var tree = await SendAsync("Page.getFrameTree", null, cancellationToken).ConfigureAwait(false);
        return tree.GetProperty("frameTree").GetProperty("frame");
    }

    private static DocumentFrame GetDocument(JsonElement frame) =>
        new(frame.GetProperty("id").GetString() ?? throw new InvalidDataException("No renderer frame identifier."),
            frame.GetProperty("loaderId").GetString() ?? throw new InvalidDataException("No renderer document identifier."));

    private static bool IsBundledOrigin(string? url) => url?.StartsWith(BundledOrigin + "/", StringComparison.Ordinal) == true;

    private Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        SendRequestAsync(id => JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { } }),
            cancellationToken);

    private async Task<JsonElement> SendRequestAsync(Func<int, ReadOnlyMemory<byte>> buildRequest, CancellationToken cancellationToken)
    {
        if (!IsOpen)
            throw new InvalidDataException("The renderer connection closed.", Volatile.Read(ref _failure)?.Error);

        var command = new PendingCommand(Interlocked.Increment(ref _id));
        if (Interlocked.CompareExchange(ref _pending, command, null) is not null)
            throw new InvalidOperationException("A theme command is already awaiting a reply.");

        var sendStarted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = buildRequest(command.Id);
            await RequireOwnerAsync(_ownerMatches, cancellationToken).ConfigureAwait(false);
            if (!IsOpen)
                throw new InvalidDataException("The renderer connection closed.", Volatile.Read(ref _failure)?.Error);
            cancellationToken.ThrowIfCancellationRequested();
            // After a send begins, cancellation can leave the renderer's result unknown.
            sendStarted = true;
            await _socket.SendAsync(message, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            var reply = await command.Reply.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await RequireOwnerAsync(_ownerMatches, cancellationToken).ConfigureAwait(false);
            return reply;
        }
        catch (Exception error) when (error is WebSocketException or IOException
            || (sendStarted && error is OperationCanceledException))
        {
            Fail(error, error is OperationCanceledException ? "connection-command-cancelled" : "connection-transport-failed");
            throw;
        }
        finally
        {
            Interlocked.CompareExchange(ref _pending, null, command);
        }
    }

    private async Task ReceiveAsync()
    {
        var buffer = new byte[8192];
        var data = new ArrayBufferWriter<byte>();
        try
        {
            while (IsOpen)
            {
                data.Clear();
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await _socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                    if (part.MessageType == WebSocketMessageType.Close)
                    {
                        Fail(new InvalidDataException("The renderer closed the connection."), "connection-socket-closed");
                        return;
                    }
                    if (data.WrittenCount + part.Count > MaximumReplyBytes)
                    {
                        Fail(new InvalidDataException("The renderer message exceeded the size limit."), "connection-message-too-large");
                        return;
                    }
                    if (part.MessageType != WebSocketMessageType.Text)
                        throw new InvalidDataException("The renderer sent an invalid response.");

                    data.Write(buffer.AsSpan(0, part.Count));
                }
                while (!part.EndOfMessage);

                using var message = JsonDocument.Parse(data.WrittenMemory, new JsonDocumentOptions { MaxDepth = 32 });
                ReadMessage(message.RootElement);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or WebSocketException or JsonException
            or InvalidOperationException or KeyNotFoundException or OperationCanceledException or FormatException)
        {
            Fail(error, error is IOException or WebSocketException ? "connection-transport-failed" : "connection-protocol-error");
        }
    }

    private void ReadMessage(JsonElement message)
    {
        if (message.TryGetProperty("id", out var responseId))
        {
            var command = Volatile.Read(ref _pending);
            if (command is null || responseId.GetInt32() != command.Id || command.Reply.Task.IsCompleted)
                throw new InvalidDataException("Unexpected renderer command response.");

            if (message.TryGetProperty("result", out var payload))
                command.Reply.TrySetResult(payload.Clone());
            else
                command.Reply.TrySetException(new InvalidDataException("The renderer did not confirm the operation."));
            return;
        }

        var method = message.GetProperty("method").GetString();
        var current = Volatile.Read(ref _frame);
        if (method is "Inspector.detached" or "Inspector.targetCrashed")
        {
            Fail(new InvalidDataException("The renderer target ended."), "connection-target-ended");
            return;
        }

        if (current is null)
            return;

        if (method == "Page.frameNavigated")
        {
            var frame = message.GetProperty("params").GetProperty("frame");
            if (!frame.TryGetProperty("parentId", out _) && (GetDocument(frame) != current
                || !IsBundledOrigin(frame.GetProperty("url").GetString())))
                Fail(new InvalidDataException("The renderer opened a different document."), "connection-document-changed");
        }
        else if (method == "Page.frameDetached" && message.GetProperty("params").GetProperty("frameId").GetString() == current.Id)
        {
            Fail(new InvalidDataException("The renderer document detached."), "connection-document-changed");
        }
        else if (method == "CSS.styleSheetRemoved"
            && IsOwnedStyleSheet(message.GetProperty("params").GetProperty("styleSheetId").GetString()))
        {
            Fail(new InvalidDataException("The renderer removed the theme stylesheet."), "connection-stylesheet-removed");
        }
    }

    private bool IsOwnedStyleSheet(string? styleSheetId) =>
        styleSheetId is not null
        && (styleSheetId == Volatile.Read(ref _styleSheet) || styleSheetId == Volatile.Read(ref _tintSheet));

    private static async Task RequireOwnerAsync(Func<bool> ownerMatches, CancellationToken cancellationToken)
    {
        // The native check cannot be interrupted. Bound the wait and discard its result on cancellation.
        var matches = await Task.Run(ownerMatches, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!matches)
            throw new IOException("The renderer listener ownership changed.");
    }

    private void Fail(Exception error, string activity)
    {
        var failure = new ConnectionFailure(error, activity);
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _failure, failure, null) is not null)
            return;

        _socket.Abort();
        Volatile.Read(ref _pending)?.Reply.TrySetException(error);
        ConnectionLost?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _socket.Dispose();
        _transport.Dispose();
        Volatile.Read(ref _pending)?.Reply.TrySetException(new ObjectDisposedException(nameof(LoopbackCdpConnection)));
    }
}
