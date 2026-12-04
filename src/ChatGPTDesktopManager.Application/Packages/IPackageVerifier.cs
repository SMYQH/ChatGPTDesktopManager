using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public interface IPackageVerifier
{
    Task<PackageVerificationResult> VerifyAsync(
        string packagePath, PackageRelease expectedRelease, CancellationToken cancellationToken);
}
