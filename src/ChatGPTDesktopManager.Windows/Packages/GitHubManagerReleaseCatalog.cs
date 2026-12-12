using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class GitHubManagerReleaseCatalog : IManagerReleaseCatalog
{
    private const string Project = "SMYQH/ChatGPTDesktopManager";
    private const string Endpoint = "https://api.github.com/repos/" + Project + "/releases/latest";
    internal const string Releases = "https://github.com/" + Project + "/releases/";
    private const string InstallerName = "Setup.exe";
    private const int MaximumResponseBytes = 256 * 1024;
    private const int InitialResponseBytes = 8 * 1024;
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };
    private readonly HttpClient _http;
    private readonly bool _supportsInstaller;

    public GitHubManagerReleaseCatalog() : this(Http, RuntimeInformation.OSArchitecture) { }

    internal GitHubManagerReleaseCatalog(HttpClient http, Architecture architecture)
    {
        _http = http;
        _supportsInstaller = architecture is Architecture.X64 or Architecture.Arm64;
    }

    public async Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        if (!_supportsInstaller)
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd("ChatGPTDesktopManager");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var reply = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (reply.StatusCode == HttpStatusCode.NotFound)
            return null;
        reply.EnsureSuccessStatusCode();
        var contentLength = reply.Content.Headers.ContentLength;
        if (contentLength > MaximumResponseBytes)
            return null;

        await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes = new byte[contentLength is { } known ? (int)known + 1 : InitialResponseBytes];
        var read = 0;
        while (true)
        {
            read += await input.ReadAtLeastAsync(bytes.AsMemory(read), bytes.Length - read, false, timeout.Token)
                .ConfigureAwait(false);
            if (read > MaximumResponseBytes)
                return null;
            if (read < bytes.Length)
                break;

            Array.Resize(ref bytes, Math.Min(bytes.Length * 2, MaximumResponseBytes + 1));
        }

        using var document = JsonDocument.Parse(bytes.AsMemory(0, read), new JsonDocumentOptions { MaxDepth = 20 });
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()
            || tag is null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Build < 0 || tag != "v" + version.ToString()
            || version.Major > ushort.MaxValue || version.Minor > ushort.MaxValue
            || version.Build > ushort.MaxValue || version.Revision > ushort.MaxValue)
            return null;

        if (version.Revision < 0)
            version = new Version(version.Major, version.Minor, version.Build, 0);

        var page = Releases + "tag/" + tag;
        if (!HasText(release, "html_url", page)
            || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        var download = Releases + "download/" + tag + "/" + InstallerName;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind == JsonValueKind.Object && HasText(asset, "name", InstallerName)
                && HasText(asset, "state", "uploaded") && HasText(asset, "browser_download_url", download)
                && asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number
                && size.TryGetInt64(out var length) && length > 0)
                return new ManagerRelease(version, new Uri(page), InstallerName, ReadSha256(asset), length);
        }

        return null;
    }

    private static string? ReadSha256(JsonElement asset)
    {
        const string prefix = "sha256:";
        if (!asset.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String
            || digest.GetString() is not { } value || value.Length != prefix.Length + 64
            || !value.StartsWith(prefix, StringComparison.Ordinal))
            return null;

        var hash = value[prefix.Length..];
        return hash.All(Uri.IsHexDigit) ? hash : null;
    }

    private static bool HasText(JsonElement element, string property, string expected) =>
        element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String && value.GetString() == expected;
}
