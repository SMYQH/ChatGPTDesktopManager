using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class UpdatesPage : UserControl
{
    public UpdatesPage(InstallViewModel packages, ManagedUpdatePolicyViewModel policy, bool canChangePolicy)
    {
        InitializeComponent();
        Package.Content = new InstallPage(packages, showRemoval: false);
        Schedule.Content = new UpdateSchedulePage();
        Policy.Content = new ManagedUpdatePolicyPage(policy, canChangePolicy);
    }
}
