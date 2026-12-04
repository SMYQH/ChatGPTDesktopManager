using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal sealed class LoopbackCdpConnection : IDisposable
{
    private const int MaximumReplyBytes = 128 * 1024;
    private readonly ClientWebSocket _socket;
    private readonly HttpMessageInvoker _transport;
    private readonly Func<bool> _ownerMatches;
    private readonly byte[] _receive = new byte[8192];
    private int _id;
    private string? _frame;
    private string? _styleSheet;

    private LoopbackCdpConnection(ClientWebSocket socket, HttpMessageInvoker transport, Func<bool> ownerMatches)
    {
        _socket = socket;
        _transport = transport;
        _ownerMatches = ownerMatches;
    }

    public static async Task<LoopbackCdpConnection> ConnectAsync(int port, Func<bool> ownerMatches,
        CancellationToken cancellationToken)
    {
        RequireOwner(ownerMatches);
        var authority = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        using var response = await http.GetAsync("http://" + authority + "/json/list",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaximumReplyBytes)
            throw new InvalidDataException("The renderer target list was rejected.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var targetList = new byte[MaximumReplyBytes + 1];
        var size = await stream.ReadAtLeastAsync(targetList, targetList.Length, false, cancellationToken)
            .ConfigureAwait(false);
        if (size == targetList.Length)
            throw new InvalidDataException("The renderer target list exceeded the size limit.");

        var endpoint = ReadPageEndpoint(targetList.AsMemory(0, size), authority);
        RequireOwner(ownerMatches);
        var socket = new ClientWebSocket();
        var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        try
        {
            socket.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan;
            await socket.ConnectAsync(endpoint, transport, cancellationToken).ConfigureAwait(false);
            var connection = new LoopbackCdpConnection(socket, transport, ownerMatches);
            await connection.InitializeAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            socket.Dispose();
            transport.Dispose();
            throw;
        }
    }

    internal static Uri ReadPageEndpoint(ReadOnlyMemory<byte> data, string authority)
    {
        using var list = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
        if (list.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid renderer target list.");

        Uri? endpoint = null;
        foreach (var target in list.RootElement.EnumerateArray())
        {
            if (target.GetProperty("type").GetString() != "page" || !IsOfficialOrigin(target.GetProperty("url").GetString()))
                continue;
            var id = target.GetProperty("id").GetString();
            if (id is null || id.Length is < 1 or > 64 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new InvalidDataException("Invalid renderer target identifier.");

            var allowed = "ws://" + authority + "/devtools/page/" + id;
            if (endpoint is not null || target.GetProperty("webSocketDebuggerUrl").GetString() != allowed)
                throw new InvalidDataException("Ambiguous or unexpected renderer endpoint.");
            endpoint = new Uri(allowed);
        }
        return endpoint ?? throw new InvalidDataException("No official ChatGPT page was found.");
    }

    private static bool IsOfficialOrigin(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IdnHost == "chatgpt.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        _frame = await GetFrameAsync(cancellationToken).ConfigureAwait(false);
        await SendAsync("DOM.enable", null, cancellationToken).ConfigureAwait(false);
        await SendAsync("CSS.enable", null, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetStyleAsync(string text, CancellationToken cancellationToken)
    {
        if (_frame != await GetFrameAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException("The official renderer document changed.");

        if (_styleSheet is null)
        {
            var result = await SendAsync("CSS.createStyleSheet", new { frameId = _frame }, cancellationToken).ConfigureAwait(false);
            _styleSheet = result.GetProperty("styleSheetId").GetString()
                ?? throw new InvalidDataException("No stylesheet was created.");
        }

        await SendAsync("CSS.setStyleSheetText", new { styleSheetId = _styleSheet, text }, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> GetFrameAsync(CancellationToken cancellationToken)
    {
        var tree = await SendAsync("Page.getFrameTree", null, cancellationToken).ConfigureAwait(false);
        var frame = tree.GetProperty("frameTree").GetProperty("frame");
        if (!IsOfficialOrigin(frame.GetProperty("url").GetString()))
            throw new InvalidDataException("The renderer origin changed.");
        return frame.GetProperty("id").GetString() ?? throw new InvalidDataException("No renderer frame identifier.");
    }

    private async Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        RequireOwner(_ownerMatches);
        var id = ++_id;
        var message = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { } });
        await _socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);

        for (var eventCount = 0; eventCount < 128; eventCount++)
        {
            var data = new ArrayBufferWriter<byte>();
            ValueWebSocketReceiveResult part;
            do
            {
                part = await _socket.ReceiveAsync(_receive.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (part.MessageType != WebSocketMessageType.Text || data.WrittenCount + part.Count > MaximumReplyBytes)
                    throw new InvalidDataException("The renderer response was rejected.");

                data.Write(_receive.AsSpan(0, part.Count));
            }
            while (!part.EndOfMessage);

            using var reply = JsonDocument.Parse(data.WrittenMemory, new JsonDocumentOptions { MaxDepth = 32 });
            if (!reply.RootElement.TryGetProperty("id", out var responseId))
            {
                if (_styleSheet is not null
                    && reply.RootElement.TryGetProperty("method", out var notification)
                    && notification.GetString() == "CSS.styleSheetRemoved"
                    && reply.RootElement.GetProperty("params").GetProperty("styleSheetId").GetString() == _styleSheet)
                    throw new InvalidDataException("The renderer removed the theme stylesheet.");
                continue;
            }
            if (responseId.GetInt32() != id || !reply.RootElement.TryGetProperty("result", out var payload))
                throw new InvalidDataException("The renderer did not confirm the operation.");

            RequireOwner(_ownerMatches);
            return payload.Clone();
        }
        throw new InvalidDataException("Too many renderer messages before the response.");
    }

    private static void RequireOwner(Func<bool> ownerMatches)
    {
        if (!ownerMatches())
            throw new InvalidDataException("The renderer listener ownership changed.");
    }

    public void Dispose()
    {
        _socket.Dispose();
        _transport.Dispose();
    }
}
