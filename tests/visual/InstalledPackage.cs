using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ManagerVisualTests;

// Test-only. Resolve the official Store registration rather than accepting a path from the command line.
internal sealed record InstalledPackage(string Version, string AppDirectory)
{
    internal static InstalledPackage? Read()
    {
        var package = WindowsChatGptPackageInstaller.FindInstalled(new PackageManager());
        if (package is null)
            return null;
        if (package.IsDevelopmentMode || package.SignatureKind != PackageSignatureKind.Store ||
            package.Id.FamilyName != PackageRelease.OfficialFamily || package.Id.Name != PackageRelease.OfficialIdentity ||
            !package.Id.Publisher.Equals(PackageRelease.OfficialPublisher, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected the official Store registration.");
        var directory = Path.Combine(package.InstalledLocation.Path, "app");
        if (!File.Exists(Path.Combine(directory, "ChatGPT.exe")))
            throw new InvalidDataException("The registered ChatGPT executable is unavailable.");
        var v = package.Id.Version;
        return new($"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", directory);
    }
}
