using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class DiagnosticsViewModelTests
{
    [Fact]
    public async Task Copies_only_the_sanitized_export()
    {
        var clipboard = new ClipboardProbe();
        var model = new DiagnosticsViewModel(new LogStub(), clipboard);
        await model.CopyLogCommand.ExecuteAsync(null);
        Assert.Equal("safe export", clipboard.Text);
    }

    private sealed class LogStub : IDiagnosticLog
    {
        public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) =>
            Task.FromResult("safe export");
    }

    private sealed class ClipboardProbe : IClipboardService
    {
        public string? Text { get; private set; }

        public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken)
        {
            Text = text;
            return Task.FromResult(true);
        }
    }
}
