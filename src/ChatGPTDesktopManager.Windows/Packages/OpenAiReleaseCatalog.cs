using System.Net;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class OpenAiReleaseCatalog : IReleaseCatalog
{
    private readonly HttpClient _http;

    public OpenAiReleaseCatalog() : this(OfficialPackageHttpClient.Shared) { }

    public OpenAiReleaseCatalog(HttpClient http) => _http = http;

    public async Task<PackageRelease?> GetLatestAsync(
        PackageArchitecture architecture, CancellationToken cancellationToken)
    {
        var officialUri = PackageRelease.GetOfficialUri(architecture);
        using var request = new HttpRequestMessage(HttpMethod.Head, officialUri);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (response.RequestMessage?.RequestUri != officialUri)
            throw new InvalidDataException("The package source changed.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        var identity = ReadSingle(response, "x-ms-meta-package_identity");
        if (response.StatusCode != HttpStatusCode.OK
            || identity != PackageRelease.OfficialIdentity
            || ReadSingle(response, "x-ms-meta-architecture") != PackageRelease.GetArchitectureLabel(architecture)
            || !Version.TryParse(ReadSingle(response, "x-ms-meta-package_version"), out var version)
            || response.Content.Headers.ContentLength is not { } length)
            throw new InvalidDataException("Invalid official package metadata.");

        try
        {
            return new PackageRelease(version, architecture, officialUri, length, PackageRelease.OfficialPublisher,
                identity, entityTag: response.Headers.ETag is { IsWeak: false } etag ? etag.Tag : null);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid official package metadata.", error);
        }
    }

    private static string? ReadSingle(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values))
            return null;

        using var entries = values.GetEnumerator();
        if (!entries.MoveNext())
            return null;

        var first = entries.Current;
        return entries.MoveNext() ? null : first;
    }
}
