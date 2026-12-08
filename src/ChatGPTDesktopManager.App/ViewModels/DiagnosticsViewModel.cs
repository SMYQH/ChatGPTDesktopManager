using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public enum DiagnosticCopyStatus { None, Copied, Empty, Failed }

public sealed class DiagnosticsViewModel : ObservableObject
{
    private DiagnosticCopyStatus _copyStatus;

    public DiagnosticsViewModel(IDiagnosticLog log, IClipboardService clipboard,
        Func<CancellationToken, Task<Version?>>? readChatGptVersion = null)
    {
        CopyLogCommand = new AsyncRelayCommand(async cancellationToken =>
        {
            CopyStatus = DiagnosticCopyStatus.None;
            try
            {
                var export = await log.ExportSanitizedAsync(cancellationToken);
                CopyStatus = string.IsNullOrEmpty(export)
                    ? DiagnosticCopyStatus.Empty
                    : await clipboard.SetTextAsync(await AddContextAsync(export, readChatGptVersion, cancellationToken),
                        cancellationToken)
                        ? DiagnosticCopyStatus.Copied
                        : DiagnosticCopyStatus.Failed;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                CopyStatus = DiagnosticCopyStatus.Failed;
            }
        });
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

    public DiagnosticCopyStatus CopyStatus
    {
        get => _copyStatus;
        private set => SetProperty(ref _copyStatus, value);
    }
}
