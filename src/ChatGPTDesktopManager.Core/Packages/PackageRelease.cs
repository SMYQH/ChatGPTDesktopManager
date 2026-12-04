namespace ChatGPTDesktopManager.Core.Packages;

public sealed record PackageRelease
{
    public const string OfficialIdentity = "OpenAI.Codex";
    public const string OfficialPublisher = "CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B";
    public const string OfficialFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    public const long MaximumPackageBytes = 2L * 1024 * 1024 * 1024;

    public PackageRelease(Version version, PackageArchitecture architecture, Uri downloadUri,
        long size, string publisher, string identity, string? sha256 = null, string? entityTag = null)
    {
        if (version.Revision < 0
            || version.Major > ushort.MaxValue || version.Minor > ushort.MaxValue
            || version.Build > ushort.MaxValue || version.Revision > ushort.MaxValue)
            throw new ArgumentException("The package requires a four-part MSIX version.", nameof(version));
        if (!downloadUri.IsAbsoluteUri || !string.Equals(downloadUri.AbsoluteUri,
            GetOfficialUri(architecture).AbsoluteUri, StringComparison.Ordinal))
            throw new ArgumentException("Unexpected package download URL.", nameof(downloadUri));
        if (size is <= 0 or > MaximumPackageBytes)
            throw new ArgumentOutOfRangeException(nameof(size));
        if (!string.Equals(identity, OfficialIdentity, StringComparison.Ordinal))
            throw new ArgumentException("Unexpected package identity.", nameof(identity));
        if (!string.Equals(publisher, OfficialPublisher, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Unexpected package publisher.", nameof(publisher));
        if (sha256 is not null && (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Invalid SHA-256 digest.", nameof(sha256));

        Version = version;
        Architecture = architecture;
        DownloadUri = downloadUri;
        Size = size;
        Publisher = OfficialPublisher;
        Identity = OfficialIdentity;
        Sha256 = sha256;
        EntityTag = entityTag;
    }

    public Version Version { get; }
    public PackageArchitecture Architecture { get; }
    public Uri DownloadUri { get; }
    public long Size { get; }
    public string Publisher { get; }
    public string Identity { get; }
    public string? Sha256 { get; }
    public string? EntityTag { get; }

    public static Uri GetOfficialUri(PackageArchitecture architecture) =>
        new($"https://persistent.oaistatic.com/codex-app-prod/ChatGPT-{GetArchitectureLabel(architecture)}.msix");

    public static string GetArchitectureLabel(PackageArchitecture architecture) => architecture switch
    {
        PackageArchitecture.X64 => "x64",
        PackageArchitecture.Arm64 => "arm64",
        _ => throw new ArgumentOutOfRangeException(nameof(architecture))
    };
}
