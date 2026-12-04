namespace ChatGPTDesktopManager.Core.Packages;

public enum PackageVerificationFailure
{
    Unverified, None, Length, Hash, Signature, Manifest, Identity, Publisher, Architecture, Version, Inaccessible
}

public readonly record struct PackageVerificationResult(PackageVerificationFailure Failure)
{
    public bool IsValid => Failure == PackageVerificationFailure.None;
}
