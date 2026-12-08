using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Windows.Diagnostics;

namespace ChatGPTDesktopManager.App.Services;

internal static class AppActivityLog
{
    public static IDiagnosticLog Log { get; } = new LocalDiagnosticLog(Path.Combine(UpdateSettings.DataDirectory, "Diagnostics"));

    public static Task RecordAsync(string feature, string activity) => Log.RecordAsync(feature, activity);
}
