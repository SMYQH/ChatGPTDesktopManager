using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public enum DiagnosticCopyStatus { None, Copied, Empty, Failed }

public sealed class DiagnosticsViewModel : ObservableObject
{
    private DiagnosticCopyStatus _copyStatus;

    public DiagnosticsViewModel(IDiagnosticLog log, IClipboardService clipboard)
    {
        CopyLogCommand = new AsyncRelayCommand(async cancellationToken =>
        {
            CopyStatus = DiagnosticCopyStatus.None;
            try
            {
                var export = await log.ExportSanitizedAsync(cancellationToken);
                CopyStatus = string.IsNullOrEmpty(export)
                    ? DiagnosticCopyStatus.Empty
                    : await clipboard.SetTextAsync(
                        $"exported-by\t{ManagerDeployment.DiagnosticBuild}{Environment.NewLine}{export}", cancellationToken)
                        ? DiagnosticCopyStatus.Copied
                        : DiagnosticCopyStatus.Failed;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                CopyStatus = DiagnosticCopyStatus.Failed;
            }
        });
    }

    public IAsyncRelayCommand CopyLogCommand { get; }

    public DiagnosticCopyStatus CopyStatus
    {
        get => _copyStatus;
        private set => SetProperty(ref _copyStatus, value);
    }
}
