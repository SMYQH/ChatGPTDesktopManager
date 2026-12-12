using System.Diagnostics;

namespace ChatGPTDesktopManager.Application.Diagnostics;

public static class DiagnosticLogging
{
    public static async Task RecordAsync(this IDiagnosticLog? log, string feature, string activity,
        DiagnosticMeasurement? measurement = null, int? nativeError = null, Version? packageVersion = null)
    {
        if (log is null)
            return;
        try
        {
            await log.WriteAsync(new DiagnosticEvent(DateTimeOffset.UtcNow, feature, activity,
                NativeError: nativeError, Measurement: measurement, PackageVersion: packageVersion),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must not prevent the user operation from completing.
        }
    }

    public static Task RecordElapsedAsync(this IDiagnosticLog? log, string feature, string activity, Stopwatch elapsed) =>
        log.RecordAsync(feature, activity, new(DiagnosticUnit.Milliseconds, elapsed.ElapsedMilliseconds));
}
