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
        if (!IsAllowed(entry.Feature, entry.EventName)
            || IsNativeError(entry.Feature, entry.EventName) != (entry.NativeError is < 0))
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_directory);
                using var access = await AcquireFileAccessAsync(cancellationToken).ConfigureAwait(false);
                var current = Path.Combine(_directory, "activity.log");
                var detail = entry.NativeError is < 0 and { } error ? $"\t0x{error:X8}" : "";
                var line = string.Create(CultureInfo.InvariantCulture, $"{entry.Timestamp:O}\t{entry.Feature}\t{entry.EventName}{detail}\n");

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
                        var fields = line.Split('\t', 5);
                        if (fields.Length is not (3 or 4))
                            continue;

                        var feature = fields[1];
                        var eventName = fields[2];
                        if (!IsAllowed(feature, eventName)
                            || !DateTimeOffset.TryParseExact(fields[0], "O", CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out var timestamp))
                            continue;

                        var hasNativeError = IsNativeError(feature, eventName);
                        if (hasNativeError != (fields.Length == 4))
                            continue;
                        var detail = "";
                        if (hasNativeError)
                        {
                            var code = fields[3].AsSpan();
                            if (code.Length != 10 || !code.StartsWith("0x", StringComparison.Ordinal)
                                || !int.TryParse(code[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var error)
                                || error >= 0)
                                continue;
                            detail = $"\t0x{error:X8}";
                        }
                        export.Append(CultureInfo.InvariantCulture, $"{timestamp:O}\t{feature}\t{eventName}{detail}").AppendLine();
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

    private static bool IsAllowed(ReadOnlySpan<char> feature, ReadOnlySpan<char> name)
    {
        if (feature is "install" or "updates" or "policy" or "appearance" or "community"
            && name is "started" or "completed" or "cancelled" or "failed")
        {
            return true;
        }

        return feature switch
        {
            "app" => name is "started",
            "install" => IsInstallEvent(name),
            "policy" => name is "disable-completed" or "disable-failed" or "disable-cancelled"
                or "restore-completed" or "restore-failed" or "restore-cancelled",
            "appearance" => name is "start-completed" or "start-failed" or "start-cancelled"
                or "start-app-must-exit" or "start-access-denied" or "start-consent-required"
                or "start-dream-skin-active" or "start-dream-skin-unverified"
                or "start-app-unavailable" or "start-activation-failed" or "start-debug-launch-denied"
                or "start-process-unverified" or "start-listener-unverified"
                or "start-renderer-unverified" or "start-profile-unsupported"
                or "apply-completed" or "apply-failed" or "apply-cancelled"
                or "apply-surface-unavailable" or "apply-theme-unreadable"
                or "pause-completed" or "pause-failed" or "pause-cancelled"
                or "resume-completed" or "resume-failed" or "resume-cancelled"
                or "resume-surface-unavailable"
                or "restore-completed" or "restore-pending" or "restore-record-blocked"
                or "restore-restart-failed" or "restore-cancelled",
            "updates" => name is "manager-check-completed" or "manager-check-failed"
                or "schedule-save-completed" or "schedule-save-failed" or "notification-registration-failed"
                or "scheduled-no-update" or "scheduled-deferred" or "scheduled-installed" or "scheduled-failed"
                or "scheduled-source-unavailable" or "scheduled-timeout" or "scheduled-invalid-metadata"
                or "scheduled-access-denied" or "scheduled-source-changed" or "scheduled-insufficient-space"
                or "scheduled-invalid-package",
            _ => false
        };
    }

    private static bool IsNativeError(ReadOnlySpan<char> feature, ReadOnlySpan<char> name) =>
        feature is "install" && name is "deploy-native-error" or "reinstall-native-error" or "remove-native-error";

    private static bool IsInstallEvent(ReadOnlySpan<char> name)
    {
        if (name is "local-query-failed")
            return true;

        var separator = name.IndexOf('-');
        if (separator < 0)
            return false;
        var action = name[..separator];
        var outcome = name[(separator + 1)..];
        if (action is not ("check" or "deploy" or "remove" or "reinstall"))
            return false;
        if (outcome is "started" or "completed" or "cancelled" or "failed" or "timeout"
            or "access-denied" or "invalid-data" or "source-unavailable" or "busy" or "insufficient-space")
            return true;

        return action switch
        {
            "check" => outcome is "invalid-metadata" or "architecture-unsupported" or "windows-unsupported",
            "deploy" => outcome is "already-current" or "not-installed" or "deferred" or "paused"
                or "invalid-package" or "source-changed" or "native-error"
                or "verification-unverified" or "verification-none" or "verification-length" or "verification-hash"
                or "verification-signature" or "verification-manifest" or "verification-identity" or "verification-publisher"
                or "verification-architecture" or "verification-version" or "verification-inaccessible",
            "remove" => outcome is "not-installed" or "preservation-unavailable" or "native-error",
            "reinstall" => outcome is "not-installed" or "invalid-package" or "native-error",
            _ => false
        };
    }
}
