using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ShellPage
{
    private async Task NavigateAsync(ControlActions input, ShellSection section)
    {
        var target = (NavigationViewItem)Navigation.MenuItems[(int)section];
        await input.SelectAsync(target, "Navigate-" + section, () => target.IsSelected &&
            _viewModel.CurrentSection == section && Heading.Text == Strings.Get(section.ToString()) &&
            SectionContent.Content is FrameworkElement { IsLoaded: true });
        Require(ThemeNotice.IsOpen && ThemeRisk, "Navigation lost the pinned warning.");
    }

    internal async Task CheckSectionActionsAsync(ControlActions input, string data, Action<string> observe)
    {
        var toggle = Children(Navigation).OfType<Button>().Single(b => b.Name == "TogglePaneButton");
        var open = Navigation.IsPaneOpen;
        await input.ClickAsync(toggle, "TogglePane", () => Navigation.IsPaneOpen != open, "Navigation.TogglePaneButton");
        await input.ClickAsync(toggle, "RestorePane", () => Navigation.IsPaneOpen == open, "Navigation.TogglePaneButton");
        await UntilAsync(() => !Navigation.IsPaneOpen || Navigation.DisplayMode == NavigationViewDisplayMode.Expanded,
            "Navigation did not restore its original layout.");
        var log = new TestActivity();
        var diagnostics = new DiagnosticsPage(new DiagnosticsViewModel(log, log, _ => Task.FromResult<Version?>(null)));
        _pages[ShellSection.Diagnostics] = diagnostics;
        await NavigateAsync(input, ShellSection.Diagnostics);
        await diagnostics.CheckDiagnosticActionsAsync(input, log, observe);
        await CheckSettingsAsync(input, data, observe);
        await CheckUpdatesAsync(input, data, observe);
        await NavigateAsync(input, ShellSection.Appearance);
        SetNotice(ProtocolNotice, true);
        await UntilAsync(() => ProtocolNotice.IsOpen && ProtocolNotice.ActualHeight > 0, "Protocol notice unavailable.");
        observe("ProtocolNotice");
        await input.ClickAsync(Children(ProtocolNotice).OfType<Button>().Single(b => b.Name == "CloseButton"),
            "DismissNotice", () => !ProtocolNotice.IsOpen && ProtocolNotice.Visibility == Visibility.Collapsed, "ProtocolNotice.CloseButton");
    }
}

internal sealed class TestActivity : IDiagnosticLog, IClipboardService
{
    internal int Reads { get; private set; }
    internal int Clears { get; private set; }
    internal int Copies { get; private set; }

    public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken) =>
        throw new InvalidDataException("Unexpected diagnostic write.");

    public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken)
    {
        Reads++;
        const string stamp = "2026-10-04T08:00:00.0000000+00:00";
        return Task.FromResult(Clears == 0 ? $"{stamp}\tapp\tstarted\n{stamp}\tinstall\tcheck-failed" : "");
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        Clears++;
        return Task.CompletedTask;
    }

    public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken)
    {
        Require(text.Contains("check-failed") && text.Contains("started"), "Missing sanitized diagnostic entries.");
        Copies++;
        return Task.FromResult(true);
    }
}

public sealed partial class DiagnosticsPage
{
    internal async Task CheckDiagnosticActionsAsync(ControlActions input, TestActivity log, Action<string> observe)
    {
        Button Find(string name) => Children(this).OfType<Button>().Single(b => ControlActions.Id(b) == name);
        await UntilAsync(() => !ViewModel.IsBusy && ViewModel.EventCount == 2, "Missing diagnostic entries.");
        await input.ToggleAsync(IssueFilter, "FilterIssues", () => ViewModel.IssuesOnly && ViewModel.VisibleEvents.Count == 1);
        var reads = log.Reads;
        await input.ClickAsync(Find("RefreshDiagnostics"), "Refresh", () => !ViewModel.IsBusy && log.Reads == reads + 1);
        await input.ClickAsync(Find("DiagnosticsCopyButton"), "Copy", () => ViewModel.Status == DiagnosticStatus.Copied
            && Feedback.IsOpen && log.Copies == 1);
        observe("Copied");
        await input.ClickAsync(Children(Feedback).OfType<Button>().Single(b => b.Name == "CloseButton"), "DismissFeedback",
            () => !Feedback.IsOpen && Feedback.Visibility == Visibility.Collapsed, "Feedback.CloseButton");
        const string title = "DiagnosticClearTitle";
        await input.AnswerAsync(await input.OpenAsync(ClearButton, title), title, false,
            () => !_confirmingClear && ViewModel.EventCount == 2 && log.Clears == 0);
        await input.AnswerAsync(await input.OpenAsync(ClearButton, title), title, true,
            () => !ViewModel.IsBusy && ViewModel.Status == DiagnosticStatus.Cleared && ViewModel.EventCount == 0 && log.Clears == 1);
        await input.ClickAsync(Find("DiagnosticsCopyButton"), "Empty", () => ViewModel.Status == DiagnosticStatus.Empty && log.Copies == 1);
        observe("EmptyDiagnostics");
    }
}
