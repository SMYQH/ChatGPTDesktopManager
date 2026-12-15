using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.Core.Appearance;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class ShellViewModel : ObservableObject
{
    private ShellSection _currentSection = ShellSection.Install;
    private string? _exitFailureKey;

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

    internal (string Title, string Message) GetThemeWarning(CdpPortStatus portStatus, string? sessionStatusKey,
        string? exitFailureKey = null)
    {
        var locked = portStatus == CdpPortStatus.ClosureUnconfirmed && sessionStatusKey == "ThemeRestoreRecordBlocked";
        if (portStatus == CdpPortStatus.Closed || locked)
            _exitFailureKey = null;
        else if (exitFailureKey is not null)
            _exitFailureKey = exitFailureKey;

        return (locked ? "ThemeRestoreRecordBlocked" : _exitFailureKey ?? "ThemeSessionTitle.Text",
            ThemeWarningKey(portStatus, sessionStatusKey));
    }

    internal static string ThemeWarningKey(CdpPortStatus portStatus, string? sessionStatusKey) =>
        portStatus switch
        {
            CdpPortStatus.ClosureUnconfirmed when sessionStatusKey is "ThemeStarting" or "ThemeRestoreRecordBlocked" =>
                "ThemeDebuggerRisk",
            CdpPortStatus.ClosureUnconfirmed => "ThemeRecoveryWarning",
            _ => "ThemePortWarning.Text"
        };

    public ShellSection CurrentSection
    {
        get => _currentSection;
        private set => SetProperty(ref _currentSection, value);
    }

    public IRelayCommand<ShellSection> NavigateCommand { get; }
}
