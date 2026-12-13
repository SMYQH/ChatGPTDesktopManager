using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsPackageVerifier : IPackageVerifier
{
    private const string ManifestNamespace = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private const int ManifestLimit = 1024 * 1024;
    private readonly Func<FileStream, bool> _verifySignature;

    public WindowsPackageVerifier() : this(WindowsFileTrust.IsTrusted) { }

    internal WindowsPackageVerifier(Func<FileStream, bool> verifySignature) => _verifySignature = verifySignature;

    public Task<PackageVerificationResult> VerifyAsync(
        string packagePath, PackageRelease expectedRelease, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var result = await InspectAsync(packagePath, expectedRelease.Architecture, expectedRelease, cancellationToken)
                .ConfigureAwait(false);
            return new PackageVerificationResult(result.Failure);
        }, cancellationToken);

    internal Task<PackageRelease> InspectLocalAsync(string path, PackageArchitecture architecture, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (!IsLocalPackageFile(path))
                throw new PackageVerificationException(PackageVerificationFailure.Inaccessible);

            var result = await InspectAsync(path, architecture, null, token).ConfigureAwait(false);
            return result.Release ?? throw new PackageVerificationException(result.Failure);
        }, token);

    private static bool IsLocalPackageFile(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
                && Path.GetExtension(path).Equals(".msix", StringComparison.OrdinalIgnoreCase)
                && (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task<(PackageVerificationFailure Failure, PackageRelease? Release)> InspectAsync(
        string path, PackageArchitecture architecture, PackageRelease? release, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
            });
            if (file.Length is <= 0 or > PackageRelease.MaximumPackageBytes || release is not null && file.Length != release.Size)
                return (PackageVerificationFailure.Length, null);

            if (release?.Sha256 is { } expectedHash)
            {
                var hash = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(expectedHash)))
                    return (PackageVerificationFailure.Hash, null);
                file.Position = 0;
            }

            if (!_verifySignature(file))
                return (PackageVerificationFailure.Signature, null);
            cancellationToken.ThrowIfCancellationRequested();
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var manifests = zip.Entries.Where(e => e.FullName.Equals("AppxManifest.xml",
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (manifests.Length != 1 || manifests[0].Length is <= 0 or > ManifestLimit)
                return (PackageVerificationFailure.Manifest, null);

            using var manifest = manifests[0].Open();
            using var reader = XmlReader.Create(manifest, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = ManifestLimit,
                IgnoreWhitespace = true
            });
            var failure = VerifyManifest(reader, architecture, release?.Version, cancellationToken, out var version);
            if (failure != PackageVerificationFailure.None)
                return (failure, null);
            return (failure, release ?? new PackageRelease(version!, architecture, PackageRelease.GetOfficialUri(architecture),
                file.Length, PackageRelease.OfficialPublisher, PackageRelease.OfficialIdentity));
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
        {
            return (PackageVerificationFailure.Manifest, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (PackageVerificationFailure.Inaccessible, null);
        }
    }

    private static PackageVerificationFailure VerifyManifest(XmlReader reader, PackageArchitecture architecture,
        Version? expectedVersion, CancellationToken cancellationToken, out Version? version)
    {
        version = null;
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "Package"
            || reader.NamespaceURI != ManifestNamespace)
            return PackageVerificationFailure.Manifest;

        PackageVerificationFailure? identity = null;
        // Read through the end so malformed XML after the identity still fails verification.
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1
                || reader.LocalName != "Identity" || reader.NamespaceURI != ManifestNamespace)
                continue;
            if (identity is not null)
                return PackageVerificationFailure.Manifest;
            identity = VerifyIdentity(reader, architecture, expectedVersion, out version);
        }
        return identity ?? PackageVerificationFailure.Manifest;
    }

    private static PackageVerificationFailure VerifyIdentity(XmlReader reader, PackageArchitecture architecture,
        Version? expectedVersion, out Version? version)
    {
        version = null;
        if (reader.GetAttribute("Name") != PackageRelease.OfficialIdentity)
            return PackageVerificationFailure.Identity;
        if (!string.Equals(reader.GetAttribute("Publisher"), PackageRelease.OfficialPublisher, StringComparison.OrdinalIgnoreCase))
            return PackageVerificationFailure.Publisher;
        if (reader.GetAttribute("ProcessorArchitecture") != PackageRelease.GetArchitectureLabel(architecture))
            return PackageVerificationFailure.Architecture;
        if (!Version.TryParse(reader.GetAttribute("Version"), out version) || version.Revision < 0
            || version.Major > ushort.MaxValue || version.Minor > ushort.MaxValue || version.Build > ushort.MaxValue
            || version.Revision > ushort.MaxValue || expectedVersion is not null && version != expectedVersion)
            return PackageVerificationFailure.Version;
        return PackageVerificationFailure.None;
    }
}
