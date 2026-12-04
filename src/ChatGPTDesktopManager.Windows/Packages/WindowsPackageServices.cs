using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsPackageServices
{
    private readonly WindowsPackageVerifier _verifier = new();
    private readonly WindowsChatGptPackageInstaller _installer;
    private readonly OpenAiReleaseCatalog _catalog = new();

    public WindowsPackageServices() => _installer = new WindowsChatGptPackageInstaller(_verifier);

    public UninstallChatGpt CreateUninstall() => new(_installer);

    public ChatGptUpdateCoordinator CreateCoordinator(string cacheDirectory, bool resumeAfterRestart = true)
    {
        var architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => PackageArchitecture.X64,
            Architecture.Arm64 => PackageArchitecture.Arm64,
            _ => throw new PlatformNotSupportedException()
        };
        var downloader = new ResumablePackageDownloadService(cacheDirectory, _verifier, resumeAfterRestart);
        return new ChatGptUpdateCoordinator(architecture, _catalog, _installer, downloader, _verifier, _installer, cacheDirectory);
    }
}
