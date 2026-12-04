using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsPackageVerifier : IPackageVerifier
{
    private static readonly XNamespace ManifestNamespace = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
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
                MaxCharactersInDocument = ManifestLimit
            });
            var root = XDocument.Load(reader).Root;
            var identities = root?.Elements(ManifestNamespace + "Identity").Take(2).ToArray();
            if (root?.Name != ManifestNamespace + "Package" || identities?.Length != 1)
                return PackageVerificationFailure.Manifest;

            var identity = identities[0];
            if ((string?)identity.Attribute("Name") != release.Identity)
                return PackageVerificationFailure.Identity;
            if (!string.Equals((string?)identity.Attribute("Publisher"), release.Publisher, StringComparison.OrdinalIgnoreCase))
                return PackageVerificationFailure.Publisher;
            if ((string?)identity.Attribute("ProcessorArchitecture") != PackageRelease.GetArchitectureLabel(release.Architecture))
                return PackageVerificationFailure.Architecture;
            if (!Version.TryParse((string?)identity.Attribute("Version"), out var version) || version != release.Version)
                return PackageVerificationFailure.Version;
            return PackageVerificationFailure.None;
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
}
