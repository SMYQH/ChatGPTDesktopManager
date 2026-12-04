using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Packages;

public sealed record PackageEnvironment(Version WindowsVersion, bool WindowsSupported,
    PackageArchitecture? Architecture, PackageDiskSpace? DiskSpace);

public sealed record PackageDiskSpace(long CacheFreeBytes, long WindowsFreeBytes, bool SharedVolume);
