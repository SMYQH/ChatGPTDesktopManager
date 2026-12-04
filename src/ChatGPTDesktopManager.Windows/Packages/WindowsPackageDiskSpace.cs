using ChatGPTDesktopManager.Application.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

internal sealed class WindowsPackageDiskSpace(string systemVolume, Func<string, long> freeBytes)
{
    public static WindowsPackageDiskSpace Current { get; } = new(
        Path.GetPathRoot(Environment.SystemDirectory)!,
        volume => new DriveInfo(volume).AvailableFreeSpace);

    public PackageDiskSpace Read(string cacheDirectory)
    {
        var cacheVolume = Path.GetPathRoot(cacheDirectory)!;
        var shared = string.Equals(cacheVolume, systemVolume, StringComparison.OrdinalIgnoreCase);
        var windowsFree = freeBytes(systemVolume);
        var cacheFree = shared ? windowsFree : freeBytes(cacheVolume);
        return new PackageDiskSpace(cacheFree, windowsFree, shared);
    }

    public bool CanPrepare(string cacheDirectory, long packageBytes, long remainingBytes)
    {
        var space = Read(cacheDirectory);
        var staging = StagingBytes(packageBytes);
        return space.SharedVolume
            ? space.WindowsFreeBytes >= staging + remainingBytes
            : space.CacheFreeBytes >= remainingBytes && space.WindowsFreeBytes >= staging;
    }

    public bool CanDeploy(long packageBytes) => freeBytes(systemVolume) >= StagingBytes(packageBytes);

    public static bool IsDiskFull(int code) =>
        code is unchecked((int)0x80070027) or unchecked((int)0x80070070) or unchecked((int)0x80073CF4);

    // Estimate Windows staging space. The deployment service determines the actual requirements.
    private static long StagingBytes(long packageBytes) => packageBytes * 2;
}
