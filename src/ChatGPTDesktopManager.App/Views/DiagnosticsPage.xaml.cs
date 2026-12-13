using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class DiagnosticsPage : Page
{
    public DiagnosticsPage(DiagnosticsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        LiveRegion.WatchText(PreviewStatus);
        Loaded += async (_, _) =>
        {
            if (ViewModel.RefreshCommand.CanExecute(null))
                await ViewModel.RefreshCommand.ExecuteAsync(null);
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.VisibleEvents))
            {
                ActivityList.ItemsSource = ViewModel.VisibleEvents.Select(entry => new DiagnosticRow(entry)).ToArray();
                UpdateSummary();
            }
            if (args.PropertyName == nameof(ViewModel.IsBusy))
                UpdateSummary();
            if (args.PropertyName != nameof(ViewModel.CopyStatus))
                return;

            if (ViewModel.CopyStatus == DiagnosticCopyStatus.None)
            {
                CopyFeedback.IsOpen = false;
                CopyFeedback.Visibility = Visibility.Collapsed;
                return;
            }

            CopyFeedback.Severity = ViewModel.CopyStatus switch
            {
                DiagnosticCopyStatus.Failed or DiagnosticCopyStatus.AccessDenied or DiagnosticCopyStatus.ReadFailed =>
                    InfoBarSeverity.Error,
                DiagnosticCopyStatus.Busy => InfoBarSeverity.Warning,
                DiagnosticCopyStatus.Copied => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational
            };
            CopyFeedback.Message = Strings.Get($"Diagnostic{ViewModel.CopyStatus}");
            CopyFeedback.Visibility = Visibility.Visible;
            CopyFeedback.IsOpen = true;
        };
        UpdateSummary();
    }

    public DiagnosticsViewModel ViewModel { get; }

    private void OnFeedbackClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (!sender.IsOpen)
            sender.Visibility = Visibility.Collapsed;
    }

    private void UpdateSummary()
    {
        var culture = CultureInfo.CurrentCulture;
        IssueFilter.Content = string.Format(culture, Strings.Get("DiagnosticIssuesOnly"), ViewModel.IssueCount);
        var total = ViewModel.IssuesOnly ? ViewModel.IssueCount : ViewModel.EventCount;
        PreviewStatus.Text = ViewModel.IsBusy ? Strings.Get("DiagnosticReading")
            : ViewModel.CopyStatus is DiagnosticCopyStatus.ReadFailed or DiagnosticCopyStatus.AccessDenied or DiagnosticCopyStatus.Busy
                ? Strings.Get("DiagnosticUnavailable")
            : ViewModel.EventCount == 0 ? Strings.Get("DiagnosticEmpty")
            : total == 0 ? Strings.Get("DiagnosticNoIssues")
            : string.Format(culture, Strings.Get("DiagnosticShowing"), ViewModel.VisibleEvents.Count, total);
    }
}
