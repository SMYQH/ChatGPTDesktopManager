using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public enum DiagnosticStatus { None, Copied, Empty, Failed, ReadFailed, AccessDenied, Busy, Cleared, ClearFailed }

public sealed class DiagnosticsViewModel : ObservableObject
{
    private enum Operation { Idle, Refresh, Copy, Clear }

    private DiagnosticStatus _status;
    private DiagnosticPreview _preview = new();
    private bool _issuesOnly;
    private Operation _operation;

    public DiagnosticsViewModel(IDiagnosticLog log, IClipboardService clipboard,
        Func<CancellationToken, Task<Version?>>? readChatGptVersion = null)
    {
        RefreshCommand = new AsyncRelayCommand(token => RunAsync(Operation.Refresh, token), () => !IsBusy);
        CopyLogCommand = new AsyncRelayCommand(token => RunAsync(Operation.Copy, token), () => !IsBusy);
        ClearLogCommand = new AsyncRelayCommand(token => RunAsync(Operation.Clear, token), () => !IsBusy);

        async Task RunAsync(Operation operation, CancellationToken cancellationToken)
        {
            if (IsBusy)
                return;
            SetOperation(operation);
            Status = DiagnosticStatus.None;
            var writingClipboard = false;
            try
            {
                if (operation == Operation.Clear)
                {
                    await log.ClearAsync(cancellationToken);
                    SetPreview(new());
                    Status = DiagnosticStatus.Cleared;
                    return;
                }

                var (export, preview) = await ReadPreviewAsync(log, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                SetPreview(preview);
                if (operation != Operation.Copy)
                    return;
                if (string.IsNullOrEmpty(export))
                {
                    Status = DiagnosticStatus.Empty;
                    return;
                }

                var report = await AddContextAsync(export, readChatGptVersion, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                writingClipboard = true;
                Status = await clipboard.SetTextAsync(report, cancellationToken)
                    ? DiagnosticStatus.Copied : DiagnosticStatus.Failed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException)
            {
                if (operation == Operation.Clear)
                    SetPreview(await ReadRemainingAsync(log));
                else if (!writingClipboard)
                    SetPreview(new());
                Status = exception switch
                {
                    _ when writingClipboard => DiagnosticStatus.Failed,
                    UnauthorizedAccessException => DiagnosticStatus.AccessDenied,
                    IOException { HResult: unchecked((int)0x80070020) } => DiagnosticStatus.Busy,
                    _ when operation == Operation.Clear => DiagnosticStatus.ClearFailed,
                    _ => DiagnosticStatus.ReadFailed
                };
            }
            finally
            {
                SetOperation(Operation.Idle);
            }
        }
    }

    private static async Task<(string Export, DiagnosticPreview Preview)> ReadPreviewAsync(IDiagnosticLog log,
        CancellationToken token)
    {
        var export = await log.ExportSanitizedAsync(token).ConfigureAwait(false);
        return (export, DiagnosticPreview.FromSanitized(export));
    }

    private static async Task<DiagnosticPreview> ReadRemainingAsync(IDiagnosticLog log)
    {
        // Windows can allow deletion of one generation while another is locked.
        try
        {
            return (await ReadPreviewAsync(log, CancellationToken.None).ConfigureAwait(false)).Preview;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            // Keep the original clear error and avoid displaying events that may have been deleted.
            return new();
        }
    }

    private void SetPreview(DiagnosticPreview preview)
    {
        var previous = _preview;
        var visible = VisibleEvents;
        _preview = preview;
        if (previous.EventCount != EventCount)
            OnPropertyChanged(nameof(EventCount));
        if (previous.IssueCount != IssueCount)
            OnPropertyChanged(nameof(IssueCount));
        if (!visible.SequenceEqual(VisibleEvents))
            OnPropertyChanged(nameof(VisibleEvents));
    }

    private static async Task<string> AddContextAsync(string export, Func<CancellationToken, Task<Version?>>? readChatGptVersion,
        CancellationToken cancellationToken)
    {
        var version = "unknown";
        if (readChatGptVersion is not null)
        {
            try
            {
                version = (await readChatGptVersion(cancellationToken))?.ToString() ?? "not-installed";
            }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException)
            {
                // Export the recorded events even if Windows cannot read package registration.
            }
        }

        return string.Join(Environment.NewLine,
            $"exported-by\t{ManagerDeployment.DiagnosticBuild}",
            $"windows-version\t{Environment.OSVersion.Version}",
            $"architecture\tOS={RuntimeInformation.OSArchitecture}\tProcess={RuntimeInformation.ProcessArchitecture}",
            $"manager-mode\t{(ManagerDeployment.InstalledExecutable is null ? "portable" : "installed")}",
            $"chatgpt-version\t{version}",
            export);
    }

    public IAsyncRelayCommand CopyLogCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand ClearLogCommand { get; }
    public int EventCount => _preview.EventCount;
    public int IssueCount => _preview.IssueCount;
    public IReadOnlyList<DiagnosticActivity> VisibleEvents => IssuesOnly ? _preview.Issues : _preview.Recent;

    public bool IssuesOnly
    {
        get => _issuesOnly;
        set
        {
            if (SetProperty(ref _issuesOnly, value))
                OnPropertyChanged(nameof(VisibleEvents));
        }
    }

    public bool IsBusy => _operation != Operation.Idle;
    public bool IsClearing => _operation == Operation.Clear;

    private void SetOperation(Operation operation)
    {
        var clearing = IsClearing;
        _operation = operation;
        if (clearing != IsClearing)
            OnPropertyChanged(nameof(IsClearing));
        OnPropertyChanged(nameof(IsBusy));
        RefreshCommand.NotifyCanExecuteChanged();
        CopyLogCommand.NotifyCanExecuteChanged();
        ClearLogCommand.NotifyCanExecuteChanged();
    }

    public DiagnosticStatus Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }
}
