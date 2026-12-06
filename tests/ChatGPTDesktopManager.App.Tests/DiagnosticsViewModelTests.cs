using System.Reflection;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class DiagnosticsViewModelTests
{
    [Fact]
    public async Task Copies_the_exporting_build_and_sanitized_events()
    {
        var build = typeof(DiagnosticsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var clipboard = new ClipboardProbe();
        var model = new DiagnosticsViewModel(new LogStub("safe export"), clipboard);

        await model.CopyLogCommand.ExecuteAsync(null);

        Assert.Equal($"exported-by\t{build}{Environment.NewLine}safe export", clipboard.Text);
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
        public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(export);
    }

    private sealed class ClipboardProbe(string? initialText = null) : IClipboardService
    {
        public string? Text { get; private set; } = initialText;

        public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken)
        {
            Text = text;
            return Task.FromResult(true);
        }
    }
}
