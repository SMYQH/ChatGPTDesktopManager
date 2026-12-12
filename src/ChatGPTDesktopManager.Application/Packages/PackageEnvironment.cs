using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

[Flags]
public enum DeploymentWarning { None = 0, AppXSvc = 1, ClipSVC = 2, Policy = 4 }

public sealed record PackageEnvironment(Version WindowsVersion, bool WindowsSupported,
    PackageArchitecture? Architecture, PackageDiskSpace? DiskSpace, DeploymentWarning Warnings = DeploymentWarning.None);

public sealed record PackageDiskSpace(long CacheFreeBytes, long WindowsFreeBytes, bool SharedVolume);
