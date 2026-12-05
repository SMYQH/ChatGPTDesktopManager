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
            endpoint.OpenAsync(requestUri, TestContext.Current.CancellationToken));
        Assert.Equal(requestUri, Assert.Single(replies.Requests));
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
