using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class UpdateSchedulePage : Page
{
    private readonly ChatGptUpdateMode[] _choices = Enum.GetValues<ChatGptUpdateMode>();
    private readonly string? _installedExecutable = ManagerDeployment.InstalledExecutable;
    private bool _loadedOnce;
    private int _savedModeIndex = -1;

    public UpdateSchedulePage()
    {
        InitializeComponent();
        LiveRegion.WatchText(Status);
        AutomationProperties.SetName(Mode, Strings.Get("ScheduleTitle.Text"));
        Mode.ItemsSource = _choices.Select(choice => Strings.Get("Schedule" + choice)).ToArray();
        Description.Text = Strings.Get(_installedExecutable is not null ? "ScheduleDescription" : "ScheduleInstallRequired");
        SetEnabled(false);
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loadedOnce)
            return;

        _loadedOnce = true;
        try
        {
            var settings = await UpdateSettings.Store.ReadAsync(CancellationToken.None);
            _savedModeIndex = Array.IndexOf(_choices, settings.ChatGptMode);
            Mode.SelectedIndex = _savedModeIndex;
            if (_installedExecutable is not null && settings.ChatGptMode != ChatGptUpdateMode.Manual)
                await CheckSavedScheduleAsync(_installedExecutable);
            SetEnabled(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Status.Text = Strings.Get("ScheduleFailed");
        }
    }

    private async Task CheckSavedScheduleAsync(string executablePath)
    {
        try
        {
            var state = await new DailyChatGptSchedule(executablePath).ReadStateAsync(CancellationToken.None);
            Status.Text = state switch
            {
                DailyScheduleState.Inactive => Strings.Get("ScheduleInactive"),
                DailyScheduleState.Conflict => Strings.Get("ScheduleConflict"),
                _ => ""
            };
        }
        catch (Exception error) when (IsScheduleError(error))
        {
            Status.Text = Strings.Get("ScheduleStatusFailed");
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var selectedIndex = Mode.SelectedIndex;
        if (selectedIndex < 0)
            return;

        SetEnabled(false);
        var outcome = "completed";
        try
        {
            await UpdateSettings.SaveModeAsync(_choices[selectedIndex], CancellationToken.None);
            _savedModeIndex = selectedIndex;
            Status.Text = Strings.Get("ScheduleSaved");
        }
        catch (Exception error) when (IsScheduleError(error))
        {
            Status.Text = Strings.Get(error switch
            {
                DailySchedulePermissionException => "SchedulePermissionDenied",
                DailyScheduleConflictException => "ScheduleConflict",
                _ => "ScheduleFailed"
            });
            outcome = "failed";
        }
        finally
        {
            Mode.SelectedIndex = _savedModeIndex;
            SetEnabled(true);
        }
        await AppActivityLog.RecordAsync("updates", "schedule-save-" + outcome);
    }

    private static bool IsScheduleError(Exception error) => error is IOException or COMException or UnauthorizedAccessException
        or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private void SetEnabled(bool enabled) => Mode.IsEnabled = Save.IsEnabled = enabled && _installedExecutable is not null;
}
