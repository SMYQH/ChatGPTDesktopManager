using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsPackageDiskSpaceTests
{
    [Theory]
    [InlineData(@"c:\Cache", 1, 26)]
    [InlineData(@"D:\Cache", 2, 6)]
    public void Inspection_reads_each_distinct_volume_once(string cacheDirectory, int expectedReads,
        long expectedCacheFree)
    {
        var reads = 0;
        var diskSpace = new WindowsPackageDiskSpace(@"C:\", volume =>
        {
            reads++;
            return string.Equals(volume, @"C:\", StringComparison.OrdinalIgnoreCase) ? 26 : 6;
        });

        var result = diskSpace.Read(cacheDirectory);

        Assert.Equal(expectedReads, reads);
        Assert.Equal(expectedReads == 1, result.SharedVolume);
        Assert.Equal(expectedCacheFree, result.CacheFreeBytes);
        Assert.Equal(26, result.WindowsFreeBytes);
    }

    [Theory]
    [InlineData(@"c:\Cache", 25, 0, false)]
    [InlineData(@"c:\Cache", 26, 0, true)]
    [InlineData(@"D:\Cache", 19, 6, false)]
    [InlineData(@"D:\Cache", 20, 5, false)]
    [InlineData(@"D:\Cache", 20, 6, true)]
    public void Preparation_reserves_download_and_staging_on_their_respective_volumes(
        string cacheDirectory, long systemFree, long otherFree, bool expected)
    {
        var diskSpace = new WindowsPackageDiskSpace(@"C:\", volume =>
            string.Equals(volume, @"C:\", StringComparison.OrdinalIgnoreCase) ? systemFree : otherFree);

        Assert.Equal(expected, diskSpace.CanPrepare(cacheDirectory, packageBytes: 10, remainingBytes: 6));
    }
}
