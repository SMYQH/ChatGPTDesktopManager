namespace ChatGPTDesktopManager.Windows.Packages;

internal sealed class WindowsPackageDiskSpace(string systemVolume, Func<string, long> freeBytes)
{
    public static WindowsPackageDiskSpace Current { get; } = new(
        Path.GetPathRoot(Environment.SystemDirectory)!,
        volume => new DriveInfo(volume).AvailableFreeSpace);

    public bool CanPrepare(string cacheDirectory, long packageBytes, long remainingBytes)
    {
        var cacheVolume = Path.GetPathRoot(cacheDirectory)!;
        if (string.Equals(cacheVolume, systemVolume, StringComparison.OrdinalIgnoreCase))
            return freeBytes(systemVolume) >= StagingBytes(packageBytes) + remainingBytes;

        return freeBytes(cacheVolume) >= remainingBytes && CanDeploy(packageBytes);
    }

    public bool CanDeploy(long packageBytes) => freeBytes(systemVolume) >= StagingBytes(packageBytes);

    public static bool IsDiskFull(int code) =>
        code is unchecked((int)0x80070027) or unchecked((int)0x80070070) or unchecked((int)0x80073CF4);

    // Estimate Windows staging space. The deployment service determines the actual requirements.
    private static long StagingBytes(long packageBytes) => packageBytes * 2;
}
