using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Windows.Diagnostics;

namespace ChatGPTDesktopManager.App.Services;

internal static class AppActivityLog
{
    public static IDiagnosticLog Log { get; } = new LocalDiagnosticLog(Path.Combine(UpdateSettings.DataDirectory, "Diagnostics"));

    public static Task RecordAsync(string feature, string activity) => RecordAsync(Log, feature, activity);

    public static async Task RecordAsync(IDiagnosticLog? log, string feature, string activity)
    {
        if (log is null)
            return;

        try
        {
            await log.WriteAsync(new DiagnosticEvent(DateTimeOffset.UtcNow, feature, activity), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must not prevent the user operation from completing.
        }
    }
}
