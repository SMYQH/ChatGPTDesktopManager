using System.Drawing;
using System.Drawing.Imaging;

namespace WindowProbe;

// Sample window-owned pixels in memory. Never capture the desktop or persist chat pixels.
internal sealed class Frame(int width, int height, int[] rgb)
{
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    private int[] Samples { get; } = rgb;

    internal void CheckPaint()
    {
        Guard.Require(Width >= 100 && Height >= 80 && Samples.Length >= 1024,
            "Window returned an undersized image.");
        // Ignore the title bar and frame at capture. A painted border cannot certify a blank client.
        var dominant = Samples.GroupBy(pixel => pixel).Max(group => group.Count());
        Guard.Require(dominant < Samples.Length * 0.995 && Samples.Distinct().Take(12).Count() == 12,
            "PrintWindow returned blank, black or insufficiently varied pixels.");
    }

    internal double Difference(Frame other)
    {
        Guard.Require(Width == other.Width && Height == other.Height && Samples.Length == other.Samples.Length,
            "Window dimensions changed during capture.");
        var changed = 0;
        for (var index = 0; index < Samples.Length; index++)
        {
            var a = Samples[index];
            var b = other.Samples[index];
            if (Math.Abs((a & 255) - (b & 255)) > 16 || Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) > 16
                || Math.Abs((a >> 16) - (b >> 16)) > 16)
                changed++;
        }
        return (double)changed / Samples.Length;
    }

    internal static void VerifyChange(Frame before, Frame moved, Frame restored)
    {
        before.CheckPaint();
        moved.CheckPaint();
        restored.CheckPaint();
        var drift = before.Difference(restored);
        Guard.Require(drift <= 0.003 && before.Difference(moved) > Math.Max(0.005, 4 * drift),
            "Background image may be stale, frozen or unstable. No visual evidence accepted.");
    }

    internal static Frame Capture(BoundWindow window)
    {
        window.EnsureRenderable();
        var capture = Task.Run(() => CaptureCore(window));
        try
        {
            return capture.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            throw new Unavailable("PrintWindow timed out. Rendering may be suspended.");
        }
    }

    private static Frame CaptureCore(BoundWindow window)
    {
        window.EnsureRenderable();
        var hwnd = window.Hwnd;
        Guard.Require(Native.GetWindowRect(hwnd, out var bounds), "Cannot read the test window size.");
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        Guard.Require(width >= 100 && height >= 80 && (long)width * height <= 24_000_000,
            "Window cannot be captured within the image size limit.");
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var dc = graphics.GetHdc();
            try
            {
                window.EnsureRenderable();
                Guard.Require(Native.PrintWindow(hwnd, dc, 2), "PrintWindow did not render the target window.");
            }
            finally
            {
                graphics.ReleaseHdc(dc);
            }
        }
        window.EnsureRenderable();
        var pixels = new int[128 * 96];
        for (var y = 0; y < 96; y++)
        for (var x = 0; x < 128; x++)
            pixels[y * 128 + x] = bitmap.GetPixel((x + 4) * width / 136, (y + 14) * height / 114).ToArgb() & 0xffffff;
        var frame = new Frame(width, height, pixels);
        frame.CheckPaint();
        return frame;
    }
}
