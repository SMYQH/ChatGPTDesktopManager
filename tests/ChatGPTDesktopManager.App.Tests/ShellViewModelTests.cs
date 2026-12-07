using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.ViewModels;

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

    private sealed class RecordingNavigation : IAppNavigationService
    {
        public List<ShellSection> Visits { get; } = [];
        public void Navigate(ShellSection destination) => Visits.Add(destination);
    }
}
