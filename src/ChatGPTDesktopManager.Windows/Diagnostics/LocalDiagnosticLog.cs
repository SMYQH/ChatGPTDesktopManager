using System.Buffers;
using System.Globalization;
using System.Text;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.Windows.Diagnostics;

public sealed class LocalDiagnosticLog : IDiagnosticLog
{
    private const int MaxFileBytes = 128 * 1024;
    private const int SharingViolation = unchecked((int)0x80070020);
    private readonly string _directory;
    private readonly string _current;
    private readonly string _previous;
    private readonly string _lockPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LocalDiagnosticLog(string directory)
    {
        _directory = Path.GetFullPath(directory);
        _current = Path.Combine(_directory, "activity.log");
        _previous = Path.Combine(_directory, "activity.previous.log");
        _lockPath = Path.Combine(_directory, "activity.lock");
    }

    public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken)
    {
        if (!IsAllowed(entry.Feature, entry.EventName) || FormatDetail(entry.Feature, entry.EventName,
            entry.NativeError, entry.Measurement, entry.PackageVersion, entry.NetworkError) is not { } detail)
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_directory);
                using var access = await AcquireFileAccessAsync(cancellationToken).ConfigureAwait(false);
                var line = string.Create(CultureInfo.InvariantCulture, $"{entry.Timestamp:O}\t{entry.Feature}\t{entry.EventName}{detail}\n");

                if (File.Exists(_current) && new FileInfo(_current).Length + Encoding.UTF8.GetByteCount(line) > MaxFileBytes)
                    File.Move(_current, _previous, overwrite: true);

                await File.AppendAllTextAsync(_current, line, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);
    }

    public async Task<string> ExportSanitizedAsync(CancellationToken cancellationToken)
    {
        var export = new StringBuilder();
        await WithExistingLogsAsync(path => AppendFile(export, path, cancellationToken), cancellationToken).ConfigureAwait(false);
        return export.ToString();
    }

    public Task ClearAsync(CancellationToken cancellationToken) =>
        WithExistingLogsAsync(File.Delete, cancellationToken);

    private Task WithExistingLogsAsync(Action<string> action, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var access = await AcquireFileAccessAsync(cancellationToken).ConfigureAwait(false);
                // Once deletion starts, finish both generations under the same lock.
                cancellationToken.ThrowIfCancellationRequested();
                Visit(_previous);
                Visit(_current);
            }
            catch (DirectoryNotFoundException)
            {
                // No activity has been recorded yet.
            }
            finally
            {
                _gate.Release();
            }

            void Visit(string path)
            {
                try
                {
                    action(path);
                }
                catch (FileNotFoundException)
                {
                    // Either generation may be absent. Surface access errors to the caller.
                }
            }
        }, cancellationToken);

    private static void AppendFile(StringBuilder export, string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = stream.Length;
        if (length is 0 or > MaxFileBytes)
            return;

        // The bounded scan already runs on a worker. Avoid an async operation per line.
        using var reader = new StreamReader(stream);
        var buffer = ArrayPool<char>.Shared.Rent((int)length);
        try
        {
            var read = reader.ReadBlock(buffer.AsSpan(0, (int)length));
            ReadOnlySpan<char> text = buffer.AsSpan(0, read);
            foreach (var range in text.SplitAny("\r\n"))
            {
                token.ThrowIfCancellationRequested();
                if (!text[range].IsEmpty)
                    AppendSanitized(export, text[range]);
            }
        }
        finally
        {
            // A manually edited log can contain private data that was rejected by the sanitizer.
            ArrayPool<char>.Shared.Return(buffer, clearArray: true);
        }
    }

    private async Task<FileStream> AcquireFileAccessAsync(CancellationToken cancellationToken)
    {
        for (var retry = 0; ; retry++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when (error.HResult == SharingViolation && retry < 20)
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void AppendSanitized(StringBuilder export, ReadOnlySpan<char> line)
    {
        var first = line.IndexOf('\t');
        if (first < 0 || !DateTimeOffset.TryParseExact(line[..first], "O",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
            return;

        var fields = line[(first + 1)..];
        var second = fields.IndexOf('\t');
        if (second < 0)
            return;
        var feature = fields[..second];
        var activity = fields[(second + 1)..];
        var third = activity.IndexOf('\t');
        var name = third < 0 ? activity : activity[..third];
        if (!IsAllowed(feature, name))
            return;

        var detail = third < 0 ? FormatDetail(feature, name) : ReadDetail(feature, name, activity[(third + 1)..]);
        if (detail is not null)
            export.Append(CultureInfo.InvariantCulture, $"{timestamp:O}\t").Append(feature).Append('\t').Append(name)
                .AppendLine(detail);
    }

    private static string? ReadDetail(ReadOnlySpan<char> feature, ReadOnlySpan<char> name, ReadOnlySpan<char> text)
    {
        var separator = text.IndexOf('\t');
        if (separator >= 0)
            return NetworkFailure.Parse(text[(separator + 1)..]) is { } network
                ? FormatDetail(feature, name, measurement: ReadMeasurement(text[..separator]), networkError: network)
                : null;
        if (text.Length == 10 && text.StartsWith("0x", StringComparison.Ordinal)
            && int.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var error))
            return FormatDetail(feature, name, error);
        const string prefix = "version=";
        if (text.StartsWith(prefix, StringComparison.Ordinal))
        {
            var value = text[prefix.Length..];
            return value.Length <= "65535.65535.65535.65535".Length && value.IndexOfAnyExcept("0123456789.") < 0
                && Version.TryParse(value, out var version)
                ? FormatDetail(feature, name, version: version) : null;
        }
        return ReadMeasurement(text) is { } metric ? FormatDetail(feature, name, measurement: metric) : null;
    }

    // Use the same field types and limits for new records and files edited outside the manager.
    private static string? FormatDetail(ReadOnlySpan<char> feature, ReadOnlySpan<char> name,
        int? nativeError = null, DiagnosticMeasurement? measurement = null, Version? version = null,
        NetworkFailure? networkError = null)
    {
        if (networkError is not null)
        {
            var networkOperation = feature is "install" && name is "check-source-unavailable" or "deploy-source-unavailable"
                || feature is "updates" && name is "manager-check-failed" or "manager-download-failed"
                    or "scheduled-source-unavailable" or "scheduled-failed";
            return networkOperation && nativeError is null && version is null
                && measurement is { Unit: DiagnosticUnit.Milliseconds } elapsed && IsValid(elapsed)
                ? Format(elapsed) + "\t" + networkError.Field : null;
        }
        if (IsNativeError(feature, name))
            return nativeError < 0 && measurement is null && version is null ? $"\t0x{nativeError:X8}" : null;
        if (nativeError is not null)
            return null;
        if (feature is "install" && name is "deploy-version-before" or "deploy-version-target" or "deploy-version-after")
            return measurement is null && version is
                { Major: <= ushort.MaxValue, Minor: <= ushort.MaxValue, Build: >= 0 and <= ushort.MaxValue,
                    Revision: >= 0 and <= ushort.MaxValue } ? $"\tversion={version}" : null;
        if (version is not null)
            return null;
        if (measurement is not { } metric)
            return "";
        return IsValid(metric) ? Format(metric) : null;
    }

    private static DiagnosticMeasurement? ReadMeasurement(ReadOnlySpan<char> text)
    {
        var separator = text.IndexOf('=');
        if (separator < 0 || !long.TryParse(text[(separator + 1)..], NumberStyles.None,
            CultureInfo.InvariantCulture, out var value))
            return null;

        DiagnosticUnit? unit = text[..separator] switch
        {
            "duration-ms" => DiagnosticUnit.Milliseconds,
            "bytes" => DiagnosticUnit.Bytes,
            "count" => DiagnosticUnit.Count,
            _ => null
        };
        return unit is { } known ? new(known, value) : null;
    }

    private static bool IsValid(DiagnosticMeasurement measurement) => measurement.Unit switch
    {
        DiagnosticUnit.Milliseconds => measurement.Value is >= 0 and <= 86_400_000,
        DiagnosticUnit.Bytes => measurement.Value is >= 0 and <= 1_099_511_627_776,
        DiagnosticUnit.Count => measurement.Value is >= 0 and <= 1_000_000,
        _ => false
    };

    private static string Format(DiagnosticMeasurement measurement)
    {
        var key = measurement.Unit switch
        {
            DiagnosticUnit.Milliseconds => "duration-ms",
            DiagnosticUnit.Bytes => "bytes",
            DiagnosticUnit.Count => "count",
            _ => throw new ArgumentOutOfRangeException(nameof(measurement))
        };
        return string.Create(CultureInfo.InvariantCulture, $"\t{key}={measurement.Value}");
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
            "app" => name is "started" or "launch-installed" or "launch-portable"
                or "activation-notification" or "activation-theme-link" or "activation-link-rejected",
            "install" => IsInstallEvent(name) || name is "download-size" or "download-cache-hit"
                or "download-resume" or "download-retry" or "download-parallel" or "download-fallback" or "download-verified",
            "policy" => name is "read-started" or "read-no-local-block" or "read-local-disabled" or "read-failed"
                or "disable-started" or "disable-completed" or "disable-failed" or "disable-cancelled"
                or "restore-started" or "restore-completed" or "restore-failed" or "restore-cancelled"
                || IsPolicyFailure(name),
            "settings" => name is "cache-load-started" or "cache-load-completed" or "cache-load-failed"
                or "cache-open-started" or "cache-open-completed" or "cache-open-failed"
                or "cache-save-started" or "cache-save-completed" or "cache-save-failed"
                or "cache-save-invalid" or "cache-save-busy" or "cache-save-access-denied"
                or "cache-browse-started" or "cache-browse-completed" or "cache-browse-cancelled" or "cache-browse-failed",
            "community" => name is "catalog-started" or "catalog-completed" or "catalog-failed" or "catalog-cancelled" or "catalog-entry-count"
                or "import-started" or "import-completed" or "import-failed" or "import-cancelled",
            "appearance" => name is "start-completed" or "start-failed" or "start-cancelled"
                or "start-app-must-exit" or "start-restore-pending" or "start-access-denied" or "start-consent-required"
                or "start-close-denied" or "start-close-unverified" or "start-close-pending" or "start-close-failed"
                or "start-dream-skin-active" or "start-dream-skin-unverified"
                or "start-app-unavailable" or "start-activation-failed" or "start-debug-launch-denied"
                or "start-process-unverified" or "start-listener-unverified"
                or "start-renderer-unverified" or "start-profile-unsupported"
                or "apply-completed" or "apply-failed" or "apply-cancelled"
                or "apply-surface-unavailable" or "apply-theme-unreadable" or "apply-wallpaper-not-rendered"
                or "pause-completed" or "pause-failed" or "pause-cancelled"
                or "resume-completed" or "resume-failed" or "resume-cancelled"
                or "resume-surface-unavailable" or "resume-wallpaper-not-rendered"
                or "palette-verified" or "palette-read-failed" or "apply-preference-save-failed"
                or "restore-completed" or "restore-failed" or "restore-pending" or "restore-record-blocked" or "restore-cancelled"
                or "start-started" or "apply-started" or "resume-started" or "pause-started" or "restore-started"
                or "launch-current-profile" or "launch-wallpaper-profile" or "launch-package-fallback"
                or "launch-process-verified" or "launch-listener-verified" or "connection-lost"
                or "connection-socket-closed" or "connection-document-changed" or "connection-target-ended"
                or "connection-stylesheet-removed" or "connection-transport-failed" or "connection-protocol-error"
                or "connection-message-too-large" or "connection-command-cancelled"
                or "stylesheet-wallpaper" or "stylesheet-acknowledged" or "stylesheet-surface-missing"
                or "wallpaper-verified" or "wallpaper-surface-lost" or "wallpaper-background-missing"
                or "wallpaper-background-covered" or "wallpaper-image-unavailable" or "wallpaper-probe-failed"
                or "wallpaper-probe-timeout"
                or "transparency-started" or "transparency-completed" or "transparency-failed" or "transparency-cancelled"
                or "transparency-acknowledged" or "transparency-verified" or "transparency-surface-lost"
                or "transparency-background-missing" or "transparency-background-covered"
                or "transparency-image-unavailable" or "transparency-timeout" or "transparency-rejected"
                or "transparency-save-failed" or "transparency-read-failed"
                or "stylesheet-timeout" or "stylesheet-rejected" or "library-read" or "library-read-failed"
                or "theme-import-started" or "theme-import-completed" or "theme-import-failed" or "theme-import-cancelled"
                or "theme-picker-failed" or "wallpaper-picker-failed"
                or "wallpaper-preview-invalid" or "wallpaper-preview-access-denied" or "wallpaper-preview-failed"
                or "theme-import-invalid" or "wallpaper-import-invalid" or "theme-import-conflict" or "wallpaper-import-conflict"
                or "theme-import-access-denied" or "wallpaper-import-access-denied"
                or "theme-import-refresh-failed" or "wallpaper-import-refresh-failed"
                or "wallpaper-import-started" or "wallpaper-import-completed" or "wallpaper-import-failed" or "wallpaper-import-cancelled",
            "updates" => name is "manager-check-completed" or "manager-check-failed" or "manager-check-cancelled"
                or "manager-check-started" or "manager-check-current" or "manager-check-available" or "manager-check-unavailable"
                or "manager-check-unverified" or "manager-download-started" or "manager-download-verified"
                or "manager-check-timeout" or "manager-check-invalid-metadata"
                or "manager-download-timeout" or "manager-download-access-denied"
                or "manager-download-invalid" or "manager-download-cancelled" or "manager-download-failed"
                or "manager-install-started" or "manager-install-launched" or "manager-install-cancelled" or "manager-install-failed"
                or "schedule-save-completed" or "schedule-save-failed" or "notification-registration-failed"
                or "schedule-save-started" or "schedule-save-conflict" or "schedule-save-access-denied"
                or "schedule-state-inactive" or "schedule-state-conflict" or "schedule-state-failed" or "schedule-load-failed"
                or "scheduled-started" or "scheduled-manual" or "scheduled-cancelled" or "notification-delivery-failed"
                or "scheduled-no-update" or "scheduled-deferred" or "scheduled-installed" or "scheduled-failed"
                or "scheduled-source-unavailable" or "scheduled-timeout" or "scheduled-invalid-metadata"
                or "scheduled-access-denied" or "scheduled-source-changed" or "scheduled-insufficient-space"
                or "scheduled-invalid-package" || (name.StartsWith("scheduled-", StringComparison.Ordinal)
                    && IsDeploymentFailure(name["scheduled-".Length..])),
            _ => false
        };
    }

    private static bool IsPolicyFailure(ReadOnlySpan<char> name)
    {
        var separator = name.IndexOf('-');
        return separator >= 0 && name[..separator] is "disable" or "restore"
            && name[(separator + 1)..] is "access-denied" or "no-backup" or "conflict" or "invalid-backup" or "invalid-document";
    }

    private static bool IsNativeError(ReadOnlySpan<char> feature, ReadOnlySpan<char> name) =>
        feature is "install" && name is "deploy-native-error" or "reinstall-native-error" or "remove-native-error";

    private static bool IsDeploymentFailure(ReadOnlySpan<char> outcome) => outcome is
        "prerequisite-failed" or "policy-blocked" or "dependency-failed" or "service-disabled"
        or "registration-failed" or "deployment-failed" or "untrusted-certificate";

    private static bool IsInstallEvent(ReadOnlySpan<char> name)
    {
        if (name is "local-query-failed" or "open-failed" or "local-selection-invalid" or "local-access-denied"
            or "local-picker-failed")
            return true;

        var separator = name.IndexOf('-');
        if (separator < 0)
            return false;
        var action = name[..separator];
        var outcome = name[(separator + 1)..];
        if (action is not ("check" or "deploy" or "remove" or "reinstall"))
            return false;
        if (action is not "check" && IsDeploymentFailure(outcome))
            return true;
        if (outcome is "started" or "completed" or "cancelled" or "failed" or "timeout"
            or "access-denied" or "invalid-data" or "source-unavailable" or "busy" or "insufficient-space")
            return true;

        return action switch
        {
            "check" => outcome is "invalid-metadata" or "architecture-unsupported" or "windows-unsupported"
                or "appx-disabled" or "licensing-disabled" or "policy-restricted",
            "deploy" => outcome is "already-current" or "not-installed" or "deferred" or "paused" or "local" or "invalid-metadata"
                or "no-release"
                or "invalid-package" or "source-changed" or "native-error"
                or "version-before" or "version-target" or "version-after"
                or "native-registered" or "native-unregistered" or "registration-pending" or "registration-mismatch"
                or "close-approved" or "close-declined"
                or "verification-unverified" or "verification-none" or "verification-length" or "verification-hash"
                or "verification-signature" or "verification-manifest" or "verification-identity" or "verification-publisher"
                or "verification-architecture" or "verification-version" or "verification-inaccessible",
            "remove" => outcome is "not-installed" or "preservation-unavailable" or "native-error",
            "reinstall" => outcome is "not-installed" or "invalid-package" or "native-error",
            _ => false
        };
    }
}
