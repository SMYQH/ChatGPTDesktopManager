using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public sealed class PackageVerificationException(PackageVerificationFailure failure)
    : IOException($"Package verification failed: {failure}.")
{
    public PackageVerificationFailure Failure { get; } = failure;
}
