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
        await using var input = await OpenAsync(_catalogUri, cancellationToken).ConfigureAwait(false);
        var bytes = new byte[MaximumCatalogSize + 1];
        var read = await input.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (read == bytes.Length)
            throw new InvalidDataException("The community catalog is too large.");
        return JsonSerializer.Deserialize<CommunityCatalog>(bytes.AsSpan(0, read), Json)
            ?? throw new InvalidDataException("The community catalog is missing.");
    }

    public async Task<Stream> OpenAsync(Uri fixedPackageUri, CancellationToken cancellationToken)
    {
        if (fixedPackageUri.Scheme != "https" || fixedPackageUri.Authority != _catalogUri.Authority
            || fixedPackageUri.UserInfo.Length > 0 || !fixedPackageUri.IsDefaultPort)
            throw new InvalidDataException("Unexpected community endpoint.");

        // Buffering is bounded by the independent limit even when the server omits Content-Length.
        using var response = await _http.GetAsync(fixedPackageUri, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("The community endpoint did not return an authorized response.");

        var limit = fixedPackageUri == _catalogUri ? MaximumCatalogSize : 32 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("The community endpoint exceeded the response limit.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var content = new MemoryStream();
        try
        {
            var buffer = new byte[8192];
            for (var read = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); read != 0;
                read = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false))
            {
                if (content.Length + read > limit)
                    throw new InvalidDataException("The community endpoint exceeded the response limit.");
                content.Write(buffer, 0, read);
            }
            content.Position = 0;
            return content;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }
}
