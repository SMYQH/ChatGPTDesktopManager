using System.Globalization;
using System.Text;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class WallpaperDebugPort
{
    private const string BrowserPath = "/devtools/browser/";
    private const int MaximumBytes = 128;

    internal static int? Read(string profile, DateTime launchTimeUtc)
    {
        var path = Path.Combine(profile, "DevToolsActivePort");
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return null;

            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> bytes = stackalloc byte[MaximumBytes + 1];
            var count = file.ReadAtLeast(bytes, bytes.Length, false);
            if (count > MaximumBytes || File.GetLastWriteTimeUtc(file.SafeFileHandle) < launchTimeUtc)
                return null;

            var record = Encoding.ASCII.GetString(bytes[..count]).AsSpan();
            var newline = record.IndexOf('\n');
            if (newline < 0 || !int.TryParse(record[..newline].TrimEnd('\r'), NumberStyles.None,
                CultureInfo.InvariantCulture, out var port) || port is < 1024 or > 65535)
                return null;

            var browser = record[(newline + 1)..].TrimEnd();
            return browser.StartsWith(BrowserPath, StringComparison.Ordinal)
                && Guid.TryParseExact(browser[BrowserPath.Length..], "D", out _) ? port : null;
        }
        catch (IOException)
        {
            // Chromium may still be creating or replacing the file.
            return null;
        }
    }
}
