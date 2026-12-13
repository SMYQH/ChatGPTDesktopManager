using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class UpdatesPage : UserControl
{
    private const double SideBySideMinimumWidth = 880;

    internal bool IsBusy => ((InstallPage)Package.Content).ViewModel.IsBusy
        || ((ManagedUpdatePolicyPage)Policy.Content).ViewModel.IsBusy;

    public UpdatesPage(InstallViewModel packages, Microsoft.UI.WindowId windowId, ManagedUpdatePolicyViewModel policy,
        bool canChangePolicy, Action openDiagnostics)
    {
        InitializeComponent();
        Package.Content = new InstallPage(packages, windowId, openDiagnostics);
        Schedule.Content = new UpdateSchedulePage();
        Policy.Content = new ManagedUpdatePolicyPage(policy, canChangePolicy);
    }

    private void OnUpdateCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var sideBySide = e.NewSize.Width >= SideBySideMinimumWidth;
        var policyColumn = sideBySide ? 1 : 0;
        if (Grid.GetColumn(Policy) == policyColumn)
            return;

        Grid.SetColumnSpan(Schedule, sideBySide ? 1 : 2);
        Grid.SetColumnSpan(Policy, sideBySide ? 1 : 2);
        Grid.SetRow(Policy, sideBySide ? 1 : 2);
        Grid.SetColumn(Policy, policyColumn);
    }
}
