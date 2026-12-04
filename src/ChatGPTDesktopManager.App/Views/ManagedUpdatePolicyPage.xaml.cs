using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ManagedUpdatePolicyPage : UserControl
{
    public ManagedUpdatePolicyPage(ManagedUpdatePolicyViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ViewModel.PropertyChanged += (_, _) => UpdateStatus();
        UpdateStatus();
        Loaded += (_, _) =>
        {
            if (ViewModel.RefreshCommand.CanExecute(null))
                ViewModel.RefreshCommand.Execute(null);
        };
    }

    public ManagedUpdatePolicyViewModel ViewModel { get; }

    private void UpdateStatus()
    {
        PolicyStatus.Text = Strings.Get(ViewModel.StatusKey);
        foreach (var action in PolicyActions.Children.OfType<Button>())
            action.IsEnabled = !ViewModel.IsBusy;
        ManagedPresent.IsEnabled = !ViewModel.IsBusy && ViewModel.ConfirmManagedCommand.CanExecute(true);
        ManagedAbsent.IsEnabled = !ViewModel.IsBusy && ViewModel.ConfirmManagedCommand.CanExecute(false);
    }

    private async void OnManagedPresent(object sender, RoutedEventArgs args)
    {
        if (ViewModel.ConfirmManagedCommand.CanExecute(true))
            await ViewModel.ConfirmManagedCommand.ExecuteAsync(true);
    }

    private async void OnManagedAbsent(object sender, RoutedEventArgs args)
    {
        if (ViewModel.ConfirmManagedCommand.CanExecute(false))
            await ViewModel.ConfirmManagedCommand.ExecuteAsync(false);
    }
}
