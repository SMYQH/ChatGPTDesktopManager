using System.Globalization;
using System.Security;
using System.Security.Principal;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public static class WindowsElevatedChatGptInstall
{
    public static async Task<PackageOperationStatus> RunAsync(string requestingUser, string path, string requestedVersion,
        string requestedSize, string requestedDigest)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User?.Value != requestingUser
                || !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return PackageOperationStatus.AccessDenied;

            if (WindowsPackageServices.ReadArchitecture() is not { } architecture
                || !Version.TryParse(requestedVersion, out var version)
                || !long.TryParse(requestedSize, NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || !Path.IsPathFullyQualified(path))
                return PackageOperationStatus.InvalidPackage;

            var release = new PackageRelease(version, architecture, PackageRelease.GetOfficialUri(architecture),
                size, PackageRelease.OfficialPublisher, PackageRelease.OfficialIdentity,
                sha256: requestedDigest.Length == 0 ? null : requestedDigest);
            var fullPath = Path.GetFullPath(path);
            var cache = LocalDownloadSettings.ValidateLocalDirectory(Path.GetDirectoryName(fullPath) ?? "");
            var name = $"ChatGPT-{PackageRelease.GetArchitectureLabel(architecture)}-{version}.msix";
            if (!string.Equals(fullPath, Path.Combine(cache, name), StringComparison.OrdinalIgnoreCase)
                || (File.GetAttributes(fullPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return PackageOperationStatus.InvalidPackage;

            // Verify again inside the elevated process. Never run a command from the caller's cache.
            var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier());
            return await installer.InstallAsync(fullPath, release, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            return PackageOperationStatus.InvalidPackage;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException)
        {
            return PackageOperationStatus.AccessDenied;
        }
    }
}
