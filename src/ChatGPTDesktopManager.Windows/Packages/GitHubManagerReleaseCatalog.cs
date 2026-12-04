using System.Net;
using System.Net.Http;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class GitHubManagerReleaseCatalog : IManagerReleaseCatalog
{
    private const string Project = "SMYQH/ChatGPTDesktopManager";
    private const string Endpoint = "https://api.github.com/repos/" + Project + "/releases/latest";
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public async Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd("ChatGPTDesktopManager");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var reply = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (reply.StatusCode == HttpStatusCode.NotFound)
            return null;
        reply.EnsureSuccessStatusCode();
        await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes = new byte[256 * 1024 + 1];
        var read = await input.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token).ConfigureAwait(false);
        if (read == bytes.Length)
            return null;

        using var document = JsonDocument.Parse(bytes.AsMemory(0, read), new JsonDocumentOptions { MaxDepth = 20 });
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()
            || tag is null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Revision < 0 || tag != "v" + version.ToString(4)
            || version.Major > ushort.MaxValue || version.Minor > ushort.MaxValue
            || version.Build > ushort.MaxValue || version.Revision > ushort.MaxValue)
            return null;

        var page = "https://github.com/" + Project + "/releases/tag/" + tag;
        if (release.GetProperty("html_url").GetString() != page)
            return null;
        return new ManagerRelease(version, new Uri(page));
    }
}
