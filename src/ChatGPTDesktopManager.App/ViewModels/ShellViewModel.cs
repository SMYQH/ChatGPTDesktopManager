using ChatGPTDesktopManager.App.Navigation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class ShellViewModel : ObservableObject
{
    private ShellSection _currentSection = ShellSection.Updates;

    public ShellViewModel(IAppNavigationService navigation)
    {
        NavigateCommand = new RelayCommand<ShellSection>(destination =>
        {
            if (destination == CurrentSection)
                return;

            navigation.Navigate(destination);
            CurrentSection = destination;
        });
    }

    public IReadOnlyList<ShellSection> Sections { get; } = Array.AsReadOnly(Enum.GetValues<ShellSection>());

    public ShellSection CurrentSection
    {
        get => _currentSection;
        private set => SetProperty(ref _currentSection, value);
    }

    public IRelayCommand<ShellSection> NavigateCommand { get; }
}
