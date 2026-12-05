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
        Task.Run(async () => new PackageVerificationResult(
            await VerifyCoreAsync(packagePath, expectedRelease, cancellationToken).ConfigureAwait(false)),
            cancellationToken);

    private async Task<PackageVerificationFailure> VerifyCoreAsync(string path, PackageRelease release,
        CancellationToken cancellationToken)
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
            if (file.Length != release.Size)
                return PackageVerificationFailure.Length;

            if (release.Sha256 is { } expectedHash)
            {
                var hash = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(expectedHash)))
                    return PackageVerificationFailure.Hash;
                file.Position = 0;
            }

            if (!_verifySignature(file))
                return PackageVerificationFailure.Signature;
            cancellationToken.ThrowIfCancellationRequested();
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var manifests = zip.Entries.Where(e => e.FullName.Equals("AppxManifest.xml",
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (manifests.Length != 1 || manifests[0].Length is <= 0 or > ManifestLimit)
                return PackageVerificationFailure.Manifest;

            using var manifest = manifests[0].Open();
            using var reader = XmlReader.Create(manifest, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = ManifestLimit,
                IgnoreWhitespace = true
            });
            return VerifyManifest(reader, release, cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
        {
            return PackageVerificationFailure.Manifest;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PackageVerificationFailure.Inaccessible;
        }
    }

    private static PackageVerificationFailure VerifyManifest(XmlReader reader, PackageRelease release,
        CancellationToken cancellationToken)
    {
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
            identity = VerifyIdentity(reader, release);
        }
        return identity ?? PackageVerificationFailure.Manifest;
    }

    private static PackageVerificationFailure VerifyIdentity(XmlReader reader, PackageRelease release)
    {
        if (reader.GetAttribute("Name") != release.Identity)
            return PackageVerificationFailure.Identity;
        if (!string.Equals(reader.GetAttribute("Publisher"), release.Publisher, StringComparison.OrdinalIgnoreCase))
            return PackageVerificationFailure.Publisher;
        if (reader.GetAttribute("ProcessorArchitecture") != PackageRelease.GetArchitectureLabel(release.Architecture))
            return PackageVerificationFailure.Architecture;
        if (!Version.TryParse(reader.GetAttribute("Version"), out var version) || version != release.Version)
            return PackageVerificationFailure.Version;
        return PackageVerificationFailure.None;
    }
}
