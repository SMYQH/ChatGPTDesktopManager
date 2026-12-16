using ChatGPTDesktopManager.Windows.Appearance;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsWallpaperDecoderTests
{
    [Theory]
    [InlineData(64, 2048, 600, 180, 5, 180, false)]
    [InlineData(2048, 64, 600, 180, 600, 18, false)]
    [InlineData(32, 48, 600, 180, 32, 48, false)]
    [InlineData(2048, 64, 600, 180, 5, 180, true)]
    [InlineData(1920, 1080, 600, 180, 320, 180, false)]
    [InlineData(1920, 1080, 1200, 360, 640, 360, false)]
    [InlineData(1920, 1080, 278, 156, 277, 156, false)]
    [InlineData(1920, 1080, 556, 312, 554, 312, false)]
    [InlineData(1080, 1920, 278, 156, 87, 156, false)]
    [InlineData(1920, 1080, 556, 312, 175, 312, true)]
    public async Task Fits_preview_pixels_without_upscaling(
        int width, int height, int boundWidth, int boundHeight, int previewWidth, int previewHeight, bool rotatedJpeg)
    {
        var token = TestContext.Current.CancellationToken;
        using var content = new InMemoryRandomAccessStream();
        var codec = rotatedJpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId;
        var encoder = await BitmapEncoder.CreateAsync(codec, content).AsTask(token);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            (uint)width, (uint)height, 96, 96, new byte[width * height * 4]);
        if (rotatedJpeg)
        {
            var metadata = new BitmapPropertySet
            {
                ["/app1/ifd/{ushort=274}"] = new BitmapTypedValue((ushort)6, PropertyType.UInt16)
            };
            await encoder.BitmapProperties.SetPropertiesAsync(metadata).AsTask(token);
        }
        await encoder.FlushAsync().AsTask(token);
        content.Seek(0);
        using var stream = content.AsStreamForRead();
        using var output = new MemoryStream();
        output.WriteByte(0);
        await stream.CopyToAsync(output, token);

        using var preview = await WindowsWallpaperDecoder.CreatePreviewAsync(output.ToArray().AsMemory(1),
            rotatedJpeg ? "jpg" : "png", ((uint)boundWidth, (uint)boundHeight), token);

        Assert.Equal(previewWidth, preview.PixelWidth);
        Assert.Equal(previewHeight, preview.PixelHeight);
    }
}
