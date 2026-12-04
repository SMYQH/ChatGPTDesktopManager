using System.Net;
using System.Net.Http.Headers;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class OpenAiReleaseCatalogTests
{
    [Theory]
    [InlineData("OpenAI.Codex", "arm64", "26.1123.13983.0", true)]
    [InlineData("Other.App", "arm64", "26.1123.13983.0", false)]
    [InlineData("OpenAI.Codex", "x64", "26.1123.13983.0", false)]
    [InlineData("OpenAI.Codex", "arm64", "invalid", false)]
    public async Task Only_accepts_matching_release_metadata(string identity, string architecture, string version, bool valid)
    {
        using var http = new HttpClient(new Handler(identity, architecture, version));
        var catalog = new OpenAiReleaseCatalog(http);
        var token = TestContext.Current.CancellationToken;
        if (valid)
        {
            var release = Assert.IsType<PackageRelease>(await catalog.GetLatestAsync(PackageArchitecture.Arm64, token));
            Assert.Equal(new Version(26, 1123, 13983, 0), release.Version);
            Assert.Equal(1024, release.Size);
            Assert.Equal("\"revision\"", release.EntityTag);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => catalog.GetLatestAsync(PackageArchitecture.Arm64, token));
        }
    }

    private sealed class Handler(string identity, string architecture, string version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Head, request.Method);
            Assert.Equal(PackageRelease.GetOfficialUri(PackageArchitecture.Arm64), request.RequestUri);

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(new byte[1024])
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
            response.Headers.Add("x-ms-meta-package_identity", identity);
            response.Headers.Add("x-ms-meta-architecture", architecture);
            response.Headers.Add("x-ms-meta-package_version", version);
            return Task.FromResult(response);
        }
    }
}
