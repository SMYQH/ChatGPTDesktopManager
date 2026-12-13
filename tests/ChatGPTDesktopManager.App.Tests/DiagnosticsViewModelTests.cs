using System.Reflection;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Windows.Diagnostics;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class DiagnosticsViewModelTests
{
    [Fact]
    public async Task Preview_is_newest_first_bounded_and_filtered_after_sanitization()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var log = new LocalDiagnosticLog(directory.FullName);
            var stamp = DateTimeOffset.UtcNow;
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "activity.previous.log"),
                [$"{stamp:O}\tinstall\tdeploy-native-error\t0x80073D02",
                 $"{stamp:O}\tinstall\tcheck-source-unavailable\tduration-ms=42\thttp-status=503",
                 $"{stamp:O}\tinstall\tcheck-failed\tprivate"], token);
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "activity.log"),
                Enumerable.Range(0, 100).Select(i => $"{stamp:O}\tapp\tstarted\tcount={i}"), token);
            var clipboard = new ClipboardProbe("previous");
            var model = new DiagnosticsViewModel(log, clipboard);
            await model.RefreshCommand.ExecuteAsync(null);

            Assert.Equal("previous", clipboard.Text);
            Assert.Equal(102, model.EventCount);
            Assert.Equal(2, model.IssueCount);
            Assert.Equal(12, model.VisibleEvents.Count);
            Assert.Equal("count=99", model.VisibleEvents[0].Detail);
            model.IssuesOnly = true;
            Assert.Equal(["check-source-unavailable", "deploy-native-error"], model.VisibleEvents.Select(e => e.Name));
            Assert.Equal(503, model.VisibleEvents[0].NetworkError?.HttpStatus);
            Assert.Equal("0x80073D02", model.VisibleEvents[1].Detail);

            await log.RecordAsync("settings", "cache-load-failed");
            await model.CopyLogCommand.ExecuteAsync(null);
            Assert.Equal(3, model.IssueCount);
            Assert.Equal("cache-load-failed", model.VisibleEvents[0].Name);
            Assert.Contains("count=0", clipboard.Text);
            Assert.Contains("cache-load-failed", clipboard.Text);
            Assert.DoesNotContain("private", clipboard.Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("deploy-verification-signature", true)]
    [InlineData("check-policy-restricted", true)]
    [InlineData("manager-download-invalid", true)]
    [InlineData("restore-record-blocked", true)]
    [InlineData("restore-pending", true)]
    [InlineData("apply-surface-unavailable", true)]
    [InlineData("schedule-save-conflict", true)]
    [InlineData("manager-check-invalid-metadata", true)]
    [InlineData("deploy-deferred", true)]
    [InlineData("connection-message-too-large", true)]
    [InlineData("reinstall-insufficient-space", true)]
    [InlineData("scheduled-deferred", false)]
    [InlineData("scheduled-no-update", false)]
    [InlineData("read-local-disabled", false)]
    [InlineData("deploy-paused", false)]
    [InlineData("transparency-cancelled", false)]
    [InlineData("manager-check-current", false)]
    public async Task Issue_filter_distinguishes_failures_from_normal_activity(string name, bool issue)
    {
        var model = new DiagnosticsViewModel(new LogStub($"{DateTimeOffset.UtcNow:O}\tinstall\t{name}\n"),
            new ClipboardProbe()) { IssuesOnly = true };
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(issue ? 1 : 0, model.IssueCount);
        Assert.Equal(model.IssueCount, model.VisibleEvents.Count);
        Assert.Equal(1, model.EventCount);
    }

    [Fact]
    public async Task Issue_filter_keeps_renderer_failure_causes_and_missing_releases_after_log_export()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            await log.RecordAsync("install", "deploy-no-release");
            await log.RecordAsync("appearance", "connection-socket-closed");
            await log.RecordAsync("appearance", "connection-document-changed");
            await log.RecordAsync("appearance", "connection-target-ended");
            await log.RecordAsync("appearance", "connection-stylesheet-removed");
            await log.RecordAsync("appearance", "connection-lost");
            var model = new DiagnosticsViewModel(log, new ClipboardProbe()) { IssuesOnly = true };
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(["connection-lost", "connection-stylesheet-removed", "connection-target-ended",
                "connection-document-changed", "connection-socket-closed", "deploy-no-release"],
                model.VisibleEvents.Select(entry => entry.Name));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Refresh_and_copy_cannot_overlap_and_cancellation_keeps_the_previous_clipboard()
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new LogStub("") { Pending = pending.Task };
        var clipboard = new ClipboardProbe("previous");
        var model = new DiagnosticsViewModel(log, clipboard);
        var copy = model.CopyLogCommand.ExecuteAsync(null);
        Assert.True(model.IsBusy);
        Assert.False(model.RefreshCommand.CanExecute(null));
        Assert.False(model.CopyLogCommand.CanExecute(null));
        model.CopyLogCommand.Cancel();
        pending.SetResult($"{DateTimeOffset.UtcNow:O}\tapp\tstarted");
        await copy;
        Assert.Equal("previous", clipboard.Text);
        Assert.False(model.IsBusy);
        Assert.Equal(DiagnosticCopyStatus.None, model.CopyStatus);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Single(model.VisibleEvents);
        Assert.True(model.CopyLogCommand.CanExecute(null));
    }

    [Fact]
    public async Task Busy_log_and_clipboard_failure_have_distinct_recovery_states()
    {
        var clipboard = new ClipboardProbe("previous") { CanWrite = false };
        var log = new LogStub($"{DateTimeOffset.UtcNow:O}\tapp\tstarted");
        var model = new DiagnosticsViewModel(log, clipboard);
        await model.CopyLogCommand.ExecuteAsync(null);
        Assert.Equal(DiagnosticCopyStatus.Failed, model.CopyStatus);
        Assert.Single(model.VisibleEvents);

        log.Error = new IOException("private", unchecked((int)0x80070020));
        await model.CopyLogCommand.ExecuteAsync(null);
        Assert.Equal(DiagnosticCopyStatus.Busy, model.CopyStatus);
        Assert.Empty(model.VisibleEvents);
        log.Error = new UnauthorizedAccessException("private");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(DiagnosticCopyStatus.AccessDenied, model.CopyStatus);
        log.Error = new IOException("private");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(DiagnosticCopyStatus.ReadFailed, model.CopyStatus);
        Assert.Equal("previous", clipboard.Text);
        log.Error = null;
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(DiagnosticCopyStatus.None, model.CopyStatus);
        Assert.Single(model.VisibleEvents);
    }

    [Fact]
    public async Task Copies_the_exporting_build_and_sanitized_events()
    {
        var build = typeof(DiagnosticsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var clipboard = new ClipboardProbe();
        var model = new DiagnosticsViewModel(new LogStub("safe export"), clipboard,
            _ => Task.FromResult<Version?>(new Version(26, 1201, 5006, 0)));

        await model.CopyLogCommand.ExecuteAsync(null);

        Assert.StartsWith($"exported-by\t{build}{Environment.NewLine}", clipboard.Text);
        Assert.Contains("windows-version\t", clipboard.Text);
        Assert.Contains("architecture\tOS=", clipboard.Text);
        Assert.Contains("manager-mode\t", clipboard.Text);
        Assert.EndsWith($"chatgpt-version\t26.1201.5006.0{Environment.NewLine}safe export", clipboard.Text);
        Assert.Equal(DiagnosticCopyStatus.Copied, model.CopyStatus);
    }

    [Fact]
    public async Task Empty_logs_keep_the_previous_clipboard_text()
    {
        var clipboard = new ClipboardProbe("previous clipboard text");
        var model = new DiagnosticsViewModel(new LogStub(""), clipboard);

        await model.CopyLogCommand.ExecuteAsync(null);

        Assert.Equal("previous clipboard text", clipboard.Text);
        Assert.Equal(DiagnosticCopyStatus.Empty, model.CopyStatus);
    }

    private sealed class LogStub(string export) : IDiagnosticLog
    {
        public Exception? Error { get; set; }
        public Task<string>? Pending { get; init; }

        public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) =>
            Error is null ? Pending ?? Task.FromResult(export) : Task.FromException<string>(Error);
    }

    private sealed class ClipboardProbe(string? initialText = null) : IClipboardService
    {
        public bool CanWrite { get; init; } = true;
        public string? Text { get; private set; } = initialText;

        public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken)
        {
            if (!CanWrite)
                return Task.FromResult(false);
            Text = text;
            return Task.FromResult(true);
        }
    }
}
