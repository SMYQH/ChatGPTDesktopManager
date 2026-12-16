using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class DiagnosticsPage : Page
{
    private bool _confirmingClear;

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
                if (!ViewModel.IsBusy)
                    UpdateSummary();
            }
            if (args.PropertyName == nameof(ViewModel.IsBusy))
                UpdateSummary();
            if (args.PropertyName != nameof(ViewModel.Status))
                return;

            if (ViewModel.Status == DiagnosticStatus.None)
            {
                Feedback.IsOpen = false;
                Feedback.Visibility = Visibility.Collapsed;
                return;
            }

            Feedback.Severity = ViewModel.Status switch
            {
                DiagnosticStatus.Failed or DiagnosticStatus.AccessDenied or DiagnosticStatus.ReadFailed
                    or DiagnosticStatus.ClearFailed => InfoBarSeverity.Error,
                DiagnosticStatus.Busy => InfoBarSeverity.Warning,
                DiagnosticStatus.Copied or DiagnosticStatus.Cleared => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational
            };
            Feedback.Message = Strings.Get($"Diagnostic{ViewModel.Status}");
            Feedback.Visibility = Visibility.Visible;
            Feedback.IsOpen = true;
        };
        UpdateSummary();
    }

    public DiagnosticsViewModel ViewModel { get; }

    private async void OnClear(object sender, RoutedEventArgs args)
    {
        if (_confirmingClear || XamlRoot is not { } owner || !ViewModel.ClearLogCommand.CanExecute(null))
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = owner,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("DiagnosticClearTitle"),
            Content = new TextBlock { Text = Strings.Get("DiagnosticClearMessage"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("DiagnosticClearConfirm"),
            CloseButtonText = Strings.Get("PackageCancel.Content"),
            DefaultButton = ContentDialogButton.Close
        };
        _confirmingClear = true;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException
            or InvalidOperationException or OperationCanceledException)
        {
            // A competing dialog or a closing window cannot authorize deletion.
            return;
        }
        finally
        {
            _confirmingClear = false;
        }

        if (IsLoaded && ViewModel.ClearLogCommand.CanExecute(null))
            await ViewModel.ClearLogCommand.ExecuteAsync(null);
    }

    private void OnFeedbackClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (!sender.IsOpen)
            sender.Visibility = Visibility.Collapsed;
    }

    private void UpdateSummary()
    {
        ClearButton.IsEnabled = !ViewModel.IsBusy;
        if (ViewModel.IsBusy)
        {
            PreviewStatus.Text = Strings.Get(ViewModel.IsClearing ? "DiagnosticClearing" : "DiagnosticReading");
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        IssueFilter.Content = string.Format(culture, Strings.Get("DiagnosticIssuesOnly"), ViewModel.IssueCount);
        var total = ViewModel.IssuesOnly ? ViewModel.IssueCount : ViewModel.EventCount;
        PreviewStatus.Text = ViewModel.EventCount switch
        {
            0 when ViewModel.Status is DiagnosticStatus.ReadFailed or DiagnosticStatus.AccessDenied
                or DiagnosticStatus.Busy or DiagnosticStatus.ClearFailed => Strings.Get("DiagnosticUnavailable"),
            0 => Strings.Get("DiagnosticEmpty"),
            _ when total == 0 => Strings.Get("DiagnosticNoIssues"),
            _ => string.Format(culture, Strings.Get("DiagnosticShowing"), ViewModel.VisibleEvents.Count, total)
        };
    }
}
