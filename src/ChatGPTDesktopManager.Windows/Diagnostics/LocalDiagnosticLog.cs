using System.Globalization;
using System.Text;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.Windows.Diagnostics;

public sealed class LocalDiagnosticLog(string directory) : IDiagnosticLog
{
    private const int MaxFileBytes = 128 * 1024;
    private const int SharingViolation = unchecked((int)0x80070020);
    private readonly string _directory = Path.GetFullPath(directory);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken)
    {
        if (!IsAllowed(entry.Feature, entry.EventName))
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_directory);
                using var access = await AcquireFileAccessAsync(cancellationToken).ConfigureAwait(false);
                var current = Path.Combine(_directory, "activity.log");
                var line = Format(entry.Timestamp, entry.Feature, entry.EventName) + "\n";

                if (File.Exists(current) && new FileInfo(current).Length + Encoding.UTF8.GetByteCount(line) > MaxFileBytes)
                    File.Move(current, Path.Combine(_directory, "activity.previous.log"), overwrite: true);

                await File.AppendAllTextAsync(current, line, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);
    }

    public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!Directory.Exists(_directory))
                    return "";

                using var access = await AcquireFileAccessAsync(cancellationToken).ConfigureAwait(false);
                var export = new StringBuilder();
                foreach (var name in new[] { "activity.previous.log", "activity.log" })
                {
                    var path = Path.Combine(_directory, name);
                    if (!File.Exists(path))
                        continue;

                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        bufferSize: 4096, useAsync: true);
                    if (stream.Length > MaxFileBytes)
                        continue;

                    using var reader = new StreamReader(stream);
                    while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                    {
                        var fields = line.Split('\t');
                        if (fields.Length == 3
                            && DateTimeOffset.TryParseExact(fields[0], "O", CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out var timestamp)
                            && IsAllowed(fields[1], fields[2]))
                        {
                            export.AppendLine(Format(timestamp, fields[1], fields[2]));
                        }
                    }
                }
                return export.ToString();
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);

    private async Task<FileStream> AcquireFileAccessAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(_directory, "activity.lock");
        for (var retry = 0; ; retry++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when (error.HResult == SharingViolation && retry < 20)
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string Format(DateTimeOffset timestamp, string feature, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"{timestamp:O}\t{feature}\t{name}");

    private static bool IsAllowed(string feature, string name) =>
        (feature, name) switch
        {
            ("app", "started") => true,
            ("install" or "updates" or "policy" or "appearance" or "community",
                "started" or "completed" or "cancelled" or "failed") => true,
            ("install", "check-completed" or "check-failed" or "check-cancelled"
                or "deploy-completed" or "deploy-failed" or "deploy-cancelled" or "deploy-paused"
                or "remove-completed" or "remove-failed" or "remove-cancelled") => true,
            ("policy", "disable-completed" or "disable-failed" or "disable-cancelled"
                or "restore-completed" or "restore-failed" or "restore-cancelled") => true,
            ("updates", "manager-check-completed" or "manager-check-failed"
                or "schedule-save-completed" or "schedule-save-failed" or "notification-registration-failed"
                or "scheduled-no-update" or "scheduled-deferred" or "scheduled-installed" or "scheduled-failed") => true,
            _ => false
        };
}
