using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public enum DiagnosticCopyStatus { None, Copied, Empty, Failed, ReadFailed, AccessDenied, Busy }

public sealed class DiagnosticsViewModel : ObservableObject
{
    private DiagnosticCopyStatus _copyStatus;
    private DiagnosticPreview _preview = new();
    private bool _issuesOnly;
    private bool _isBusy;

    public DiagnosticsViewModel(IDiagnosticLog log, IClipboardService clipboard,
        Func<CancellationToken, Task<Version?>>? readChatGptVersion = null)
    {
        RefreshCommand = new AsyncRelayCommand(token => ReadAsync(false, token), () => !IsBusy);
        CopyLogCommand = new AsyncRelayCommand(token => ReadAsync(true, token), () => !IsBusy);

        async Task ReadAsync(bool copy, CancellationToken cancellationToken)
        {
            if (IsBusy)
                return;
            IsBusy = true;
            CopyStatus = DiagnosticCopyStatus.None;
            var writingClipboard = false;
            try
            {
                var (export, preview) = await ReadPreviewAsync(log, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                SetPreview(preview);
                if (!copy)
                    return;
                if (string.IsNullOrEmpty(export))
                {
                    CopyStatus = DiagnosticCopyStatus.Empty;
                    return;
                }

                var report = await AddContextAsync(export, readChatGptVersion, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                writingClipboard = true;
                CopyStatus = await clipboard.SetTextAsync(report, cancellationToken)
                    ? DiagnosticCopyStatus.Copied : DiagnosticCopyStatus.Failed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException)
            {
                if (!writingClipboard)
                    SetPreview(new());
                CopyStatus = exception switch
                {
                    _ when writingClipboard => DiagnosticCopyStatus.Failed,
                    UnauthorizedAccessException => DiagnosticCopyStatus.AccessDenied,
                    IOException { HResult: unchecked((int)0x80070020) } => DiagnosticCopyStatus.Busy,
                    _ => DiagnosticCopyStatus.ReadFailed
                };
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    private static async Task<(string Export, DiagnosticPreview Preview)> ReadPreviewAsync(IDiagnosticLog log,
        CancellationToken token)
    {
        var export = await log.ExportSanitizedAsync(token).ConfigureAwait(false);
        return (export, DiagnosticPreview.FromSanitized(export));
    }

    private void SetPreview(DiagnosticPreview preview)
    {
        _preview = preview;
        OnPropertyChanged(nameof(EventCount));
        OnPropertyChanged(nameof(IssueCount));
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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;
            RefreshCommand.NotifyCanExecuteChanged();
            CopyLogCommand.NotifyCanExecuteChanged();
        }
    }

    public DiagnosticCopyStatus CopyStatus
    {
        get => _copyStatus;
        private set => SetProperty(ref _copyStatus, value);
    }
}
