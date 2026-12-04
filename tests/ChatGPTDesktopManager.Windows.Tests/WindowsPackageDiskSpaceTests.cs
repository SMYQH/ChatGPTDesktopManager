using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsPackageDiskSpaceTests
{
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
