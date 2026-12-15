using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class ShellViewModelTests
{
    [Fact]
    public void Navigation_updates_the_section_and_skips_duplicates()
    {
        var navigation = new RecordingNavigation();
        var viewModel = new ShellViewModel(navigation);
        Assert.Equal(ShellSection.Install, viewModel.CurrentSection);
        Assert.Equal([ShellSection.Install, ShellSection.Appearance, ShellSection.Settings, ShellSection.Diagnostics],
            viewModel.Sections);

        viewModel.NavigateCommand.Execute(ShellSection.Appearance);
        viewModel.NavigateCommand.Execute(ShellSection.Appearance);

        Assert.Equal(ShellSection.Appearance, viewModel.CurrentSection);
        Assert.Equal([ShellSection.Appearance], navigation.Visits);
    }

    [Fact]
    public void Exit_warning_tracks_verified_exit_and_drops_stale_quit_guidance()
    {
        var shell = new ShellViewModel(new RecordingNavigation());
        var pending = CdpPortStatus.ClosureUnconfirmed;
        var failure = shell.GetThemeWarning(pending, "ThemeRestorePending", "ThemeForceExitFailed");
        Assert.Equal(("ThemeForceExitFailed", "ThemeRecoveryWarning"), failure);
        Assert.Equal(failure, shell.GetThemeWarning(pending, "ThemeConnectionLost"));

        var locked = shell.GetThemeWarning(pending, "ThemeRestoreRecordBlocked", "ThemeMustRestoreBeforeExit");
        Assert.Equal(("ThemeRestoreRecordBlocked", "ThemeDebuggerRisk"), locked);
        Assert.Equal(locked, shell.GetThemeWarning(pending, "ThemeRestoreRecordBlocked"));
        Assert.Equal(("ThemeSessionTitle.Text", "ThemeRecoveryWarning"), shell.GetThemeWarning(pending, "ThemeRestorePending"));

        shell.GetThemeWarning(pending, null, "ThemeMustRestoreBeforeExit");
        shell.GetThemeWarning(CdpPortStatus.Closed, "ThemeRestored");
        Assert.Equal(("ThemeSessionTitle.Text", "ThemePortWarning.Text"), shell.GetThemeWarning(CdpPortStatus.Open, "ThemeApplied"));
    }

    private sealed class RecordingNavigation : IAppNavigationService
    {
        public List<ShellSection> Visits { get; } = [];
        public void Navigate(ShellSection destination) => Visits.Add(destination);
    }
}
