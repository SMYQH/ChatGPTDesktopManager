using System.Net;
using System.Net.Http;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Core.Community;

namespace ChatGPTDesktopManager.Windows.Community;

public static class CommunityUriActivationHandler
{
    private const string Origin = "dreamskin://apply";
    private const string VersionQuery = "?version=";

    public static string? ReadVersionId(string rawUri)
    {
        if (!rawUri.StartsWith(Origin, StringComparison.Ordinal))
            return null;

        var suffix = rawUri.AsSpan(Origin.Length);
        if (!suffix.IsEmpty && suffix[0] == '/')
            suffix = suffix[1..];
        if (!suffix.StartsWith(VersionQuery, StringComparison.Ordinal))
            return null;

        var id = suffix[VersionQuery.Length..].ToString();
        return CommunityThemeEntry.IsVersionId(id) ? id : null;
    }
}

public sealed class CommunityThemeEndpoint : ICommunityThemeCatalog, ICommunityThemeTransport
{
    private const int MaximumCatalogSize = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 10,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };
    private readonly Uri _catalogUri;
    private readonly HttpClient _http;

    public CommunityThemeEndpoint(Uri catalogUri) : this(catalogUri, Http) { }

    internal CommunityThemeEndpoint(Uri catalogUri, HttpClient http)
    {
        _catalogUri = catalogUri;
        _http = http;
    }

    public async Task<CommunityCatalog> GetAsync(CancellationToken cancellationToken)
    {
        var bytes = new byte[MaximumCatalogSize + 1];
        var read = await ReadResponseAsync(_catalogUri, bytes, MaximumCatalogSize, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<CommunityCatalog>(bytes.AsSpan(0, read), Json)
            ?? throw new InvalidDataException("The community catalog is missing.");
    }

    public Task<int> ReadPackageAsync(Uri fixedPackageUri, Memory<byte> buffer, CancellationToken cancellationToken) =>
        ReadResponseAsync(fixedPackageUri, buffer, CommunityThemeEntry.MaximumPackageBytes, cancellationToken);

    private async Task<int> ReadResponseAsync(Uri uri, Memory<byte> buffer, int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (uri.Scheme != "https" || uri.Authority != _catalogUri.Authority
            || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
            throw new InvalidDataException("Unexpected community endpoint.");
        if (buffer.IsEmpty)
            throw new ArgumentException("The response buffer needs one extra byte to detect overflow.", nameof(buffer));

        // Buffering is bounded by the independent limit even when the server omits Content-Length.
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("The community endpoint did not return an authorized response.");

        var limit = Math.Min(maximumBytes, buffer.Length - 1);
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("The community endpoint exceeded the response limit.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var read = await body.ReadAtLeastAsync(buffer[..(limit + 1)], limit + 1, false, timeout.Token).ConfigureAwait(false);
        if (read > limit)
            throw new InvalidDataException("The community endpoint exceeded the response limit.");
        return read;
    }
}
