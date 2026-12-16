using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.UI.Xaml;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ShellPage
{
    private async Task CheckUpdatesAsync(ControlActions input, string data, Action<string> observe)
    {
        var simulation = new TestPackages(ConfirmPackageCloseAsync, Path.Combine(data, "packages"));
        var install = new InstallPage(simulation.Model(), () => Select(ShellSection.Diagnostics),
            simulation.OpenAsync, simulation.PickAsync);
        var schedule = new TestSchedule();
        var commands = new TestPolicy();
        var policy = new ManagedUpdatePolicyService(commands, (_, _) => Task.FromResult(false), TimeProvider.System);
        var controls = new ManagedUpdatePolicyPage(new ManagedUpdatePolicyViewModel(policy), true);
        var scheduler = new UpdateSchedulePage(schedule);
        var updates = (UpdatesPage)_pages[ShellSection.Install];
        updates.SetContent(install, scheduler, controls);
        await NavigateAsync(input, ShellSection.Install);
        await scheduler.CheckScheduleAsync(input, schedule, observe);
        await controls.CheckPolicyAsync(input, commands, observe);
        await install.CheckPackageAsync(input, simulation, observe);
        await input.ClickAsync(install.DiagnosticAction, "OpenDiagnostics",
            () => _viewModel.CurrentSection == ShellSection.Diagnostics && SectionContent.Content is DiagnosticsPage { IsLoaded: true });
    }
}

public sealed partial class UpdatesPage
{
    internal void PreparePortableCards()
    {
        var service = new ManagedUpdatePolicyService(new TestPolicy(), (_, _) => Task.FromResult(false), TimeProvider.System);
        Policy.Content = new ManagedUpdatePolicyPage(new ManagedUpdatePolicyViewModel(service), false);
        Schedule.Content = new UpdateSchedulePage(new TestSchedule(false));
    }

    internal void SetContent(InstallPage install, UpdateSchedulePage scheduler, ManagedUpdatePolicyPage controls)
    {
        Package.Content = install;
        Schedule.Content = scheduler;
        Policy.Content = controls;
    }
}

internal sealed class TestSchedule(bool installed = true) : IUpdateSchedule
{
    internal ChatGptUpdateMode Saved { get; private set; } = ChatGptUpdateMode.NotifyDaily;
    private int _reads;
    private int _writes;
    public bool CanChange => installed;
    public Task<ChatGptUpdateMode> LoadAsync() => !installed ? Task.FromResult(ChatGptUpdateMode.Manual)
        : ++_reads == 1 ? throw new IOException() : Task.FromResult(Saved);
    public Task<DailyScheduleState> ReadStateAsync() => Task.FromResult(DailyScheduleState.Inactive);
    public Task SaveAsync(ChatGptUpdateMode mode)
    {
        if (++_writes == 1)
            throw new IOException();
        Saved = mode;
        return Task.CompletedTask;
    }
}

public sealed partial class UpdateSchedulePage
{
    internal async Task CheckScheduleAsync(ControlActions input, TestSchedule schedule, Action<string> observe)
    {
        await UntilAsync(() => RetrySchedule.Visibility == Visibility.Visible && !Mode.IsEnabled, "Missing schedule retry.");
        observe("ScheduleRetry");
        await input.ClickAsync(RetrySchedule, "ReloadSchedule", () => Mode.IsEnabled && Mode.SelectedIndex == 1
            && Status.Text == Strings.Get("ScheduleInactive"));
        await input.ChooseAsync(Mode, 2, "SelectAutomatic", () => Save.IsEnabled);
        await input.ClickAsync(Save, "RejectSchedule", () => Mode.SelectedIndex == 1 && Mode.IsEnabled
            && Status.Text == Strings.Get("ScheduleFailed") && schedule.Saved == ChatGptUpdateMode.NotifyDaily);
        await input.ChooseAsync(Mode, 0, "SelectManual", () => Save.IsEnabled);
        await input.ClickAsync(Save, "SaveSchedule", () => Mode.IsEnabled && Status.Text == Strings.Get("ScheduleSaved")
            && schedule.Saved == ChatGptUpdateMode.Manual);
    }
}

internal sealed class TestPolicy : IManagedPolicyCommands
{
    private ManagedPolicyRevision? _revision;
    internal int Reads { get; private set; }
    internal List<ManagedPolicyOperation> Requests { get; } = [];

    public Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_revision);
    }

    public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken)
    {
        Requests.Add(operation);
        if (Requests.Count == 1)
            return Task.FromResult(ManagedPolicyOutcome.AccessDenied);
        _revision = operation == ManagedPolicyOperation.Disable ? new(DateTimeOffset.UtcNow, new string('1', 64)) : null;
        return Task.FromResult(ManagedPolicyOutcome.Changed);
    }
}

public sealed partial class ManagedUpdatePolicyPage
{
    internal async Task CheckPolicyAsync(ControlActions input, TestPolicy commands, Action<string> observe)
    {
        var reads = commands.Reads;
        await input.ClickAsync(RefreshButton, "RefreshPolicy", () => !ViewModel.IsBusy && commands.Reads > reads &&
            DisableUpdates.IsEnabled && !DisableUpdates.IsOn);
        await input.ToggleAsync(DisableUpdates, "Denied", () => !ViewModel.IsBusy && !DisableUpdates.IsOn &&
            ViewModel.StatusKey == "PolicyOutcomeAccessDenied");
        observe("PolicyDenied");
        await input.ToggleAsync(DisableUpdates, "Disable", () => !ViewModel.IsBusy && DisableUpdates.IsOn &&
            ViewModel.StatusKey == "PolicyPendingRestart");
        await input.ToggleAsync(DisableUpdates, "Restore", () => !ViewModel.IsBusy && !DisableUpdates.IsOn &&
            ViewModel.StatusKey == "PolicyRestoredPendingRestart");
        Require(commands.Requests.SequenceEqual([ManagedPolicyOperation.Disable, ManagedPolicyOperation.Disable,
            ManagedPolicyOperation.Restore]), "Policy commands ran more than once.");
    }
}
