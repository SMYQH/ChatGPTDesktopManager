using System.IO.Compression;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsPackageVerifierTests
{
    [Fact]
    public async Task Missing_local_package_reports_inaccessible_without_exposing_the_selected_path()
    {
        var path = Path.Combine(Path.GetTempPath(), $"private-{Guid.NewGuid():N}.msix");
        var verifier = new WindowsPackageVerifier(_ => throw new InvalidOperationException());
        var error = await Assert.ThrowsAsync<PackageVerificationException>(() =>
            verifier.InspectLocalAsync(path, PackageArchitecture.X64, TestContext.Current.CancellationToken));
        Assert.Equal(PackageVerificationFailure.Inaccessible, error.Failure);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Theory]
    [InlineData(PackageVerificationFailure.None)]
    [InlineData(PackageVerificationFailure.Signature)]
    [InlineData(PackageVerificationFailure.Length)]
    [InlineData(PackageVerificationFailure.Hash)]
    [InlineData(PackageVerificationFailure.Version)]
    [InlineData(PackageVerificationFailure.Architecture)]
    [InlineData(PackageVerificationFailure.Identity)]
    [InlineData(PackageVerificationFailure.Publisher)]
    [InlineData(PackageVerificationFailure.Manifest, "malformed-tail")]
    [InlineData(PackageVerificationFailure.Manifest, "duplicate-identity")]
    [InlineData(PackageVerificationFailure.Manifest, "nested-identity")]
    [InlineData(PackageVerificationFailure.Manifest, "doctype")]
    public async Task Enforces_all_package_constraints(PackageVerificationFailure failure, string manifestShape = "valid")
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "package.msix");
            var identity = failure == PackageVerificationFailure.Identity ? "Other.App" : PackageRelease.OfficialIdentity;
            var publisher = failure == PackageVerificationFailure.Publisher ? "CN=Other" : PackageRelease.OfficialPublisher;
            var arch = failure == PackageVerificationFailure.Architecture ? "arm64" : "x64";
            var version = failure == PackageVerificationFailure.Version ? "1.0.0.0" : "26.1123.13983.0";
            var identityElement = $"""<Identity Name="{identity}" Publisher="{publisher}" ProcessorArchitecture="{arch}" Version="{version}" />""";
            var contents = manifestShape switch
            {
                "malformed-tail" => identityElement + "<Applications>",
                "duplicate-identity" => identityElement + identityElement,
                "nested-identity" => $"<Applications>{identityElement}</Applications>",
                _ => identityElement
            };
            await using (var file = File.Create(path))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("AppxManifest.xml").Open()))
            {
                if (manifestShape == "doctype")
                    writer.Write("<!DOCTYPE Package>");
                writer.Write($"""
                    <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
                        {contents}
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

            // Offline installs have no catalog size, hash, or version. All other checks still apply.
            if (failure is PackageVerificationFailure.Length or PackageVerificationFailure.Hash or PackageVerificationFailure.Version)
                return;
            if (result.IsValid)
            {
                var local = await verifier.InspectLocalAsync(path, PackageArchitecture.X64, TestContext.Current.CancellationToken);
                Assert.Equal(release, local);
            }
            else
            {
                var error = await Assert.ThrowsAsync<PackageVerificationException>(() =>
                    verifier.InspectLocalAsync(path, PackageArchitecture.X64, TestContext.Current.CancellationToken));
                Assert.Equal(failure, error.Failure);
            }
            Assert.True(File.Exists(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
