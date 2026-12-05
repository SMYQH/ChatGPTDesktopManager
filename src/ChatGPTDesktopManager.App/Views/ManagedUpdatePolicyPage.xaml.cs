using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ManagedUpdatePolicyPage : UserControl
{
    private readonly bool _canChangePolicy;

    public ManagedUpdatePolicyPage(ManagedUpdatePolicyViewModel viewModel, bool canChangePolicy)
    {
        _canChangePolicy = canChangePolicy;
        ViewModel = viewModel;
        InitializeComponent();
        if (!_canChangePolicy)
            PolicyDescription.Text = Strings.Get("PolicyInstallRequired");
        LiveRegion.WatchText(PolicyStatus);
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
        PolicyStatus.Visibility = ViewModel.StatusKey == "PolicyUnmanaged" ? Visibility.Collapsed : Visibility.Visible;
        PolicyStatus.Text = Strings.Get(ViewModel.StatusKey);
        DisableUpdates.IsOn = ViewModel.IsLocallyDisabled is true;
        DisableUpdates.IsEnabled = _canChangePolicy && !ViewModel.IsBusy && ViewModel.IsLocallyDisabled is not null;
        RefreshButton.IsEnabled = !ViewModel.IsBusy;
        var canConfirm = ViewModel.ConfirmManagedCommand.CanExecute(true);
        ManagedPresent.Visibility = ManagedAbsent.Visibility = canConfirm ? Visibility.Visible : Visibility.Collapsed;
        ManagedPresent.IsEnabled = ManagedAbsent.IsEnabled = !ViewModel.IsBusy && canConfirm;
    }

    private async void OnPolicyToggled(object sender, RoutedEventArgs args)
    {
        if (!_canChangePolicy || ViewModel.IsLocallyDisabled is not bool current || DisableUpdates.IsOn == current)
            return;

        var command = DisableUpdates.IsOn ? ViewModel.DisableCommand : ViewModel.RestoreCommand;
        DisableUpdates.IsOn = current;
        if (command.CanExecute(null))
            await command.ExecuteAsync(null);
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
