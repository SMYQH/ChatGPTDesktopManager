using System.Diagnostics;
using Windows.ApplicationModel;

namespace ChatGPTDesktopManager.App.Services;

internal static class InstalledManagerElevation
{
    public static string? GetSignedExecutablePath()
    {
        var package = Package.Current;
        if (package.IsDevelopmentMode || package.SignatureKind == PackageSignatureKind.None
            || package.Id.Name != "ChatGPTDesktopManager")
            return null;

        var executable = Path.Combine(package.InstalledLocation.Path, "ChatGPTDesktopManager.App.exe");
        return string.Equals(Environment.ProcessPath, executable, StringComparison.OrdinalIgnoreCase) ? executable : null;
    }

    public static ProcessStartInfo? CreateRequest() => GetSignedExecutablePath() is { } executable
        ? new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        }
        : null;
}
