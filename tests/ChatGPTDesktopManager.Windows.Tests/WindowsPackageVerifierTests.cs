using System.IO.Compression;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsPackageVerifierTests
{
    [Theory]
    [InlineData(PackageVerificationFailure.None)]
    [InlineData(PackageVerificationFailure.Signature)]
    [InlineData(PackageVerificationFailure.Length)]
    [InlineData(PackageVerificationFailure.Hash)]
    [InlineData(PackageVerificationFailure.Version)]
    [InlineData(PackageVerificationFailure.Architecture)]
    [InlineData(PackageVerificationFailure.Identity)]
    [InlineData(PackageVerificationFailure.Publisher)]
    public async Task Enforces_all_package_constraints(PackageVerificationFailure failure)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "package.msix");
            var identity = failure == PackageVerificationFailure.Identity ? "Other.App" : PackageRelease.OfficialIdentity;
            var publisher = failure == PackageVerificationFailure.Publisher ? "CN=Other" : PackageRelease.OfficialPublisher;
            var arch = failure == PackageVerificationFailure.Architecture ? "arm64" : "x64";
            var version = failure == PackageVerificationFailure.Version ? "1.0.0.0" : "26.1123.13983.0";
            await using (var file = File.Create(path))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("AppxManifest.xml").Open()))
            {
                writer.Write($"""
                    <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
                        <Identity Name="{identity}" Publisher="{publisher}" ProcessorArchitecture="{arch}" Version="{version}" />
                    </Package>
                    """);
            }

            var packageSize = new FileInfo(path).Length + (failure == PackageVerificationFailure.Length ? 1 : 0);
            var hash = failure == PackageVerificationFailure.Hash ? new string('0', 64) : null;
            var release = new PackageRelease(new Version(26, 1123, 13983, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), packageSize, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, hash);
            var verifier = new WindowsPackageVerifier(file => failure != PackageVerificationFailure.Signature);
            var result = await verifier.VerifyAsync(path, release, TestContext.Current.CancellationToken);
            Assert.Equal(failure, result.Failure);
            Assert.Equal(failure == PackageVerificationFailure.None, result.IsValid);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
