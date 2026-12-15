using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Core.Community;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class CommunityThemesPage : UserControl
{
    private readonly Func<CommunityThemeEntry, Task<bool>> _confirm;
    private bool _appearanceAvailable = true;
    private bool _showLinkedPanel;

    public CommunityThemesPage(CommunityThemesViewModel viewModel, Func<CommunityThemeEntry, Task<bool>> confirm)
    {
        ViewModel = viewModel;
        _confirm = confirm;
        InitializeComponent();
        LiveRegion.WatchText(Status);
        AutomationProperties.SetName(CommunityList, Strings.Get("CommunityThemes.Text"));
        ViewModel.PropertyChanged += (_, _) => RefreshStatus();
        Loaded += (_, _) =>
        {
            if (_showLinkedPanel)
                StartBringIntoView();
            _showLinkedPanel = false;
        };
        RefreshStatus();
    }

    public CommunityThemesViewModel ViewModel { get; }

    internal Task OpenVersionAsync(string versionId)
    {
        if (IsLoaded)
            StartBringIntoView();
        else
            _showLinkedPanel = true;
        return ViewModel.LoadAsync(versionId);
    }

    internal void SetAppearanceAvailable(bool available)
    {
        _appearanceAvailable = available;
        RefreshStatus();
    }

    private async void OnLoad(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } entry && await _confirm(entry))
            await ViewModel.ImportAsync(entry);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void RefreshStatus()
    {
        CommunityList.IsEnabled = LoadButton.IsEnabled = !ViewModel.IsBusy;
        ImportButton.IsEnabled = _appearanceAvailable && !ViewModel.IsBusy && ViewModel.Selected is not null;
        CancelButton.Visibility = ViewModel.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        CommunityList.Visibility = ViewModel.Entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = Strings.Get(ViewModel.StatusKey);
    }
}
