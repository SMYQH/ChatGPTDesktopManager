using System.Text.RegularExpressions;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Core.Community;

public sealed partial record CommunityThemeEntry(string Id, string VersionId, string Name, string Source,
    Uri DownloadUri, string Sha256, long Size, bool Reviewed, int SchemaVersion)
{
    public const int MaximumPackageBytes = 32 * 1024 * 1024;

    public static bool IsVersionId(string? value) =>
        value is not null && VersionPattern().IsMatch(value);

    public void Validate(string source, Uri downloadRoot)
    {
        if (!ThemeManifest.IsIdentifier(Id) || !IsVersionId(VersionId) || string.IsNullOrWhiteSpace(Name)
            || Name.Length > 80 || Name.Any(char.IsControl) || Source != source || !Reviewed
            || SchemaVersion != ThemeManifest.CurrentSchema || Sha256 is null || Sha256.Length != 64
            || !Sha256.All(Uri.IsHexDigit) || Size is < 22 or > MaximumPackageBytes
            || downloadRoot.Scheme != "https" || !downloadRoot.IsDefaultPort || downloadRoot.UserInfo.Length > 0
            || downloadRoot.Query.Length > 0 || downloadRoot.Fragment.Length > 0 || !downloadRoot.AbsolutePath.EndsWith('/')
            || DownloadUri is not { IsAbsoluteUri: true }
            || DownloadUri.AbsoluteUri != new Uri(downloadRoot, VersionId + ".zip").AbsoluteUri)
            throw new InvalidDataException("The community theme metadata is not trusted.");
    }

    [GeneratedRegex(@"\Aver_[a-zA-Z0-9-]{1,48}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
}
