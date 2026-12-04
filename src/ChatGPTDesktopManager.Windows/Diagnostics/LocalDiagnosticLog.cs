using System.Globalization;
using System.Text;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.Windows.Diagnostics;

public sealed class LocalDiagnosticLog(string directory) : IDiagnosticLog
{
    private const int MaxFileBytes = 128 * 1024;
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

    private static string Format(DateTimeOffset timestamp, string feature, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"{timestamp:O}\t{feature}\t{name}");

    private static bool IsAllowed(string feature, string name) =>
        (feature, name) switch
        {
            ("app", "started") => true,
            ("install" or "updates" or "policy" or "appearance" or "community",
                "started" or "completed" or "cancelled" or "failed") => true,
            _ => false
        };
}
