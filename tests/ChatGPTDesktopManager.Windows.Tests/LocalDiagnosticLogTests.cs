using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Windows.Diagnostics;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class LocalDiagnosticLogTests
{
    [Fact]
    public async Task Concurrent_instances_keep_only_approved_operation_outcomes()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "desktop-manager-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            var main = new LocalDiagnosticLog(directory);
            var scheduled = new LocalDiagnosticLog(directory);
            var timestamp = DateTimeOffset.UtcNow;
            var operations = Enumerable.Range(0, 20).SelectMany(offset => new[]
            {
                main.WriteAsync(new DiagnosticEvent(timestamp.AddSeconds(offset), "install", "check-completed"), token),
                scheduled.WriteAsync(new DiagnosticEvent(timestamp.AddSeconds(offset), "updates", "scheduled-deferred"), token)
            });
            await Task.WhenAll(operations);
            await main.WriteAsync(new DiagnosticEvent(timestamp, "install", "check-private-token"), token);

            var lines = (await main.ExportSanitizedAsync(token)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(20, lines.Count(line => line.EndsWith("\tinstall\tcheck-completed", StringComparison.Ordinal)));
            Assert.Equal(20, lines.Count(line => line.EndsWith("\tupdates\tscheduled-deferred", StringComparison.Ordinal)));
            Assert.Equal(40, lines.Length);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Export_normalizes_only_complete_approved_log_records()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string timestamp = "2026-01-01T01:02:03.0000000+08:00";
            var previous = $"{timestamp}\tapp\tstarted";
            var current = $"{timestamp}\tupdates\tscheduled-deferred";
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "activity.previous.log"),
                [previous, $"{timestamp}\tinstall\tcheck-completed\textra data"], token);
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "activity.log"),
                [$"unknown\tupdates\tscheduled-deferred", $"{timestamp}\tupdates\tprivate data", current], token);

            var export = await new LocalDiagnosticLog(directory.FullName).ExportSanitizedAsync(token);

            Assert.Equal(previous + Environment.NewLine + current + Environment.NewLine, export);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Persists_diagnostic_metadata_without_untrusted_text()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var log = new LocalDiagnosticLog(directory);
            var timestamp = DateTimeOffset.UtcNow;
            await log.WriteAsync(new DiagnosticEvent(timestamp, "install", "completed",
                "https://example.invalid/?access_token=credential .body{color:red} private text"), cancellationToken);
            await log.WriteAsync(new DiagnosticEvent(timestamp, "private text", "private text", null), cancellationToken);

            var text = await log.ExportSanitizedAsync(cancellationToken);
            Assert.Contains(timestamp.ToString("O"), text);
            Assert.Contains("install", text);
            Assert.Contains("completed", text);
            foreach (var file in Directory.EnumerateFiles(directory).Append(null))
            {
                var content = file is null ? text : await File.ReadAllTextAsync(file, cancellationToken);
                Assert.DoesNotContain("credential", content);
                Assert.DoesNotContain("access_token", content);
                Assert.DoesNotContain("color:red", content);
                Assert.DoesNotContain("private text", content);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Only_deployment_versions_with_four_bounded_components_survive_export()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            const string timestamp = "2026-12-12T13:44:03.0000000+00:00";
            var before = $"{timestamp}\tinstall\tdeploy-version-before\tversion=26.1201.5006.0";
            var target = $"{timestamp}\tinstall\tdeploy-version-target\tversion=26.1209.2770.0";
            var after = $"{timestamp}\tinstall\tdeploy-version-after\tversion=26.1201.5006.0";
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "activity.log"),
                [before, target, after, $"{target}\tprivate", target + " private", target + "0/private",
                 $"{timestamp}\tinstall\tdeploy-version-target\tversion=+26.1209.2770.0",
                 $"{timestamp}\tinstall\tdeploy-version-target\tversion=26.1209.2770.0 ",
                 $"{timestamp}\tinstall\tdeploy-version-target\tversion=26.1209.65536.0",
                 $"{timestamp}\tinstall\tdeploy-version-target\tversion=26.1209.2770",
                 $"{timestamp}\tinstall\tdeploy-version-target\tbytes=42",
                 $"{timestamp}\tinstall\tdeploy-version-target",
                 $"{timestamp}\tapp\tstarted\tversion=26.1209.2770.0"], token);

            Assert.Equal([before, target, after], (await log.ExportSanitizedAsync(token))
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Log_rejects_misplaced_mixed_and_invalid_version_details_before_writing()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var entry = new DiagnosticEvent(DateTimeOffset.UtcNow, "install", "deploy-version-target",
                SafeSummary: "private path", PackageVersion: new Version(26, 1209, 2770, 0));
            await log.WriteAsync(entry with { EventName = "check-started" }, token);
            await log.WriteAsync(entry with { NativeError = -1 }, token);
            await log.WriteAsync(entry with { Measurement = new(DiagnosticUnit.Bytes, 10) }, token);
            await log.WriteAsync(entry with { PackageVersion = new Version(1, 2, 3, 65536) }, token);
            await log.WriteAsync(entry, token);

            var lines = await File.ReadAllLinesAsync(Path.Combine(directory.FullName, "activity.log"), token);
            Assert.Equal($"{entry.Timestamp:O}\tinstall\tdeploy-version-target\tversion=26.1209.2770.0", Assert.Single(lines));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Exports_only_numeric_native_errors_for_deployment_events()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var timestamp = DateTimeOffset.UtcNow;
            await log.WriteAsync(new DiagnosticEvent(timestamp, "install", "reinstall-native-error",
                SafeSummary: "private path", NativeError: unchecked((int)0x80073D02)), token);
            var path = Path.Combine(directory.FullName, "activity.log");
            await File.AppendAllLinesAsync(path,
                [$"{timestamp:O}\tinstall\treinstall-native-error\tprivate path",
                 $"{timestamp:O}\tinstall\treinstall-native-error\t0x80073D02\tprivate path",
                 $"{timestamp:O}\tinstall\tcheck-completed\t0x80073D02"], token);

            Assert.Equal($"{timestamp:O}\tinstall\treinstall-native-error\t0x80073D02{Environment.NewLine}",
                await log.ExportSanitizedAsync(token));
            Assert.DoesNotContain("private path", (await File.ReadAllLinesAsync(path, token))[0]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Persists_appearance_events_and_drops_the_obsolete_restart_outcome()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var timestamp = DateTimeOffset.UtcNow;
            string[] events =
            [
                "transparency-started", "transparency-completed", "transparency-failed", "transparency-cancelled",
                "transparency-acknowledged", "transparency-verified", "transparency-surface-lost",
                "transparency-background-missing", "transparency-background-covered", "transparency-image-unavailable",
                "transparency-timeout", "transparency-rejected", "transparency-save-failed", "transparency-read-failed",
                "restore-failed"
            ];
            foreach (var eventName in events)
                await log.WriteAsync(new DiagnosticEvent(timestamp, "appearance", eventName), token);
            await log.WriteAsync(new DiagnosticEvent(timestamp, "appearance", "restore-restart-failed"), token);

            var lines = (await log.ExportSanitizedAsync(token)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(events.Length, lines.Length);
            foreach (var eventName in events)
                Assert.Contains(lines, line => line.EndsWith($"\tappearance\t{eventName}", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Exports_bounded_measurements_and_discards_forged_details()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var timestamp = DateTimeOffset.UtcNow;
            await log.WriteAsync(new DiagnosticEvent(timestamp, "appearance", "apply-completed",
                SafeSummary: "private detail", Measurement: new(DiagnosticUnit.Milliseconds, 42)), token);
            await log.WriteAsync(new DiagnosticEvent(timestamp, "install", "download-size",
                Measurement: new(DiagnosticUnit.Bytes, long.MaxValue)), token);
            var path = Path.Combine(directory.FullName, "activity.log");
            await File.AppendAllLinesAsync(path,
                [$"{timestamp:O}\tappearance\tapply-completed\tduration-ms=private detail",
                 $"{timestamp:O}\tappearance\tapply-completed\tduration-ms=86400001",
                 $"{timestamp:O}\tappearance\tapply-completed\tname=42",
                 $"{timestamp:O}\tinstall\tdownload-size\tbytes=70\tprivate detail"], token);

            Assert.Equal($"{timestamp:O}\tappearance\tapply-completed\tduration-ms=42{Environment.NewLine}",
                await log.ExportSanitizedAsync(token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
