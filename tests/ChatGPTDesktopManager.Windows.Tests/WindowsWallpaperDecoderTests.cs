using ChatGPTDesktopManager.Windows.Appearance;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsWallpaperDecoderTests
{
    [Theory]
    [InlineData(64, 2048, 9, 300, false)]
    [InlineData(2048, 64, 600, 18, false)]
    [InlineData(32, 48, 32, 48, false)]
    [InlineData(2048, 64, 9, 300, true)]
    public async Task Fits_preview_pixels_without_upscaling(
        int width, int height, int previewWidth, int previewHeight, bool rotatedJpeg)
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

        using var preview = await WindowsWallpaperDecoder.CreatePreviewAsync(output.ToArray().AsMemory(1), token);

        Assert.Equal(previewWidth, preview.PixelWidth);
        Assert.Equal(previewHeight, preview.PixelHeight);
    }
}
