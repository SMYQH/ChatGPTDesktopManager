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
        Assert.Equal(ShellSection.Home, viewModel.CurrentSection);

        viewModel.NavigateCommand.Execute(ShellSection.Updates);
        viewModel.NavigateCommand.Execute(ShellSection.Updates);

        Assert.Equal(ShellSection.Updates, viewModel.CurrentSection);
        Assert.Equal([ShellSection.Updates], navigation.Visits);
    }

    private sealed class RecordingNavigation : IAppNavigationService
    {
        public List<ShellSection> Visits { get; } = [];
        public void Navigate(ShellSection destination) => Visits.Add(destination);
    }
}
