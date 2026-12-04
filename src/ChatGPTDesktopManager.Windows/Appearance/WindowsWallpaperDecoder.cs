using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;

namespace ChatGPTDesktopManager.Windows.Appearance;

public static class WindowsWallpaperDecoder
{
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static Task<SoftwareBitmap> CreatePreviewAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
        Task.Run(() => DecodeAsync(bytes, DetectImageFormat(bytes.Span), preview: true, cancellationToken), cancellationToken);

    internal static async Task ValidateAsync(ReadOnlyMemory<byte> bytes, string format, CancellationToken cancellationToken)
    {
        using var bitmap = await DecodeAsync(bytes, format, preview: false, cancellationToken).ConfigureAwait(false);
    }

    internal static string DetectImageFormat(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(PngSignature))
            return "png";
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "jpg";
        throw new InvalidDataException("Wallpaper must be a valid PNG or JPEG image.");
    }

    private static async Task<SoftwareBitmap> DecodeAsync(
        ReadOnlyMemory<byte> bytes, string format, bool preview, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = MemoryMarshal.TryGetArray(bytes, out var segment)
                ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(bytes.ToArray(), writable: false);
            using var input = stream.AsRandomAccessStream();
            var codec = format == "png" ? BitmapDecoder.PngDecoderId : BitmapDecoder.JpegDecoderId;
            var decoder = await BitmapDecoder.CreateAsync(codec, input).AsTask(cancellationToken).ConfigureAwait(false);
            var width = decoder.PixelWidth;
            var height = decoder.PixelHeight;
            if (decoder.FrameCount != 1 || width is 0 or > 16384 || height is 0 or > 16384
                || (long)width * height > 50_000_000)
                throw new InvalidDataException("The wallpaper exceeds its dimension limits.");

            // Scaling uses the source axes before the decoder applies EXIF orientation.
            var scale = preview
                ? Math.Min(600d / decoder.OrientedPixelWidth, 300d / decoder.OrientedPixelHeight)
                : 512d / Math.Max(width, height);
            scale = Math.Min(1d, scale);
            var resize = new BitmapTransform
            {
                ScaledWidth = Math.Max(1u, (uint)(width * scale)),
                ScaledHeight = Math.Max(1u, (uint)(height * scale))
            };
            var orientation = preview ? ExifOrientationMode.RespectExifOrientation : ExifOrientationMode.IgnoreExifOrientation;
            var color = preview ? ColorManagementMode.ColorManageToSRgb : ColorManagementMode.DoNotColorManage;
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                resize, orientation, color).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            throw new InvalidDataException("Wallpaper decoding failed.", error);
        }
    }
}
