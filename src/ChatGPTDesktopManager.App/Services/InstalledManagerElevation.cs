using System.Diagnostics;

namespace ChatGPTDesktopManager.App.Services;

internal static class InstalledManagerElevation
{
    public static ProcessStartInfo? CreateRequest() => ManagerDeployment.InstalledExecutable is { } executable
        ? new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        }
        : null;
}
