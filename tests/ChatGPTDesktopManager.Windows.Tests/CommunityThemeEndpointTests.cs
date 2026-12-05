using System.Net;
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
        var replies = new RedirectHandler(new Uri(location));
        using var client = new HttpClient(replies);
        var endpoint = new CommunityThemeEndpoint(new Uri("https://themes.example/catalog.json"), client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            endpoint.OpenAsync(requestUri, TestContext.Current.CancellationToken));
        Assert.Equal(requestUri, Assert.Single(replies.Requests));
    }

    private sealed class RedirectHandler(Uri location) : HttpMessageHandler
    {
        public List<Uri?> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri);
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = location;
            return Task.FromResult(response);
        }
    }
}
