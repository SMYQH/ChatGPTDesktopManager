using System.Net;
using System.Text.Json;
using ChatGPTDesktopManager.Windows.Community;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class CommunityThemeEndpointTests
{
    [Theory]
    [InlineData("https://themes.example/next.zip")]
    [InlineData("https://external.example/next.zip")]
    public async Task RejectsRedirectResponses(string location)
    {
        var requestUri = new Uri("https://themes.example/releases/ver_1.zip");
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(location);
        var replies = new ResponseHandler(response);
        using var client = new HttpClient(replies);
        var endpoint = new CommunityThemeEndpoint(new Uri("https://themes.example/catalog.json"), client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            endpoint.ReadPackageAsync(requestUri, new byte[5], TestContext.Current.CancellationToken));
        Assert.Equal(requestUri, Assert.Single(replies.Requests));
    }

    [Fact]
    public async Task Stops_reading_a_chunked_package_at_the_catalog_size_plus_one()
    {
        using var body = new ChunkedBody(new byte[32]);
        using var client = new HttpClient(new ResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body)
        }));
        var endpoint = new CommunityThemeEndpoint(new Uri("https://themes.example/catalog.json"), client);
        var uri = new Uri("https://themes.example/releases/ver_1.zip");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            endpoint.ReadPackageAsync(uri, new byte[5], TestContext.Current.CancellationToken));
        Assert.Equal(5, body.BytesRead);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Reads_a_short_or_exact_package_into_the_supplied_buffer(int length)
    {
        var bytes = Enumerable.Repeat((byte)7, length).ToArray();
        using var body = new ChunkedBody(bytes);
        using var client = new HttpClient(new ResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body)
        }));
        var endpoint = new CommunityThemeEndpoint(new Uri("https://themes.example/catalog.json"), client);
        var uri = new Uri("https://themes.example/releases/ver_1.zip");
        var destination = new byte[5];

        var read = await endpoint.ReadPackageAsync(uri, destination, TestContext.Current.CancellationToken);

        Assert.Equal(length, read);
        Assert.Equal(bytes, destination[..read]);
    }

    [Fact]
    public async Task RejectsDuplicateCatalogProperties()
    {
        const string catalog = """
            {
                "expiresAt": "2025-01-01T00:00:00Z",
                "expiresAt": "2027-01-01T00:00:00Z",
                "entries": []
            }
            """;
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(catalog) };
        using var client = new HttpClient(new ResponseHandler(response));
        var endpoint = new CommunityThemeEndpoint(new Uri("https://themes.example/catalog.json"), client);

        await Assert.ThrowsAsync<JsonException>(() => endpoint.GetAsync(TestContext.Current.CancellationToken));
    }

    private sealed class ChunkedBody(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public int BytesRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer[..Math.Min(buffer.Length, 2)], cancellationToken);
            BytesRead += read;
            return read;
        }
    }

    private sealed class ResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public List<Uri?> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri);
            return Task.FromResult(response);
        }
    }
}
