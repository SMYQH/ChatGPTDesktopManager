using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class DiagnosticsPage : Page
{
    public DiagnosticsPage(DiagnosticsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ViewModel.CopyStatus))
                return;

            if (ViewModel.CopyStatus == DiagnosticCopyStatus.None)
            {
                CopyFeedback.IsOpen = false;
                return;
            }

            CopyFeedback.Severity = ViewModel.CopyStatus switch
            {
                DiagnosticCopyStatus.Failed => InfoBarSeverity.Error,
                DiagnosticCopyStatus.Copied => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational
            };
            CopyFeedback.Message = Strings.Get($"Diagnostic{ViewModel.CopyStatus}");
            CopyFeedback.IsOpen = true;
        };
    }

    public DiagnosticsViewModel ViewModel { get; }
}
