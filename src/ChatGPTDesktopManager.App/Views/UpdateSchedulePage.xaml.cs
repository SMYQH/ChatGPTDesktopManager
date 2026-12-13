using System.Diagnostics;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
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
        await LoadScheduleAsync();
    }

    private async void OnRetrySchedule(object sender, RoutedEventArgs e) => await LoadScheduleAsync();

    private async Task LoadScheduleAsync()
    {
        ShowStatus(null);
        SetEnabled(false);
        try
        {
            if (_savedModeIndex < 0)
            {
                var settings = await Task.Run(() => UpdateSettings.Store.ReadAsync(CancellationToken.None));
                _savedModeIndex = Array.IndexOf(_choices, settings.ChatGptMode);
                Mode.SelectedIndex = _savedModeIndex;
            }
            if (_installedExecutable is not null && _choices[_savedModeIndex] != ChatGptUpdateMode.Manual)
                await CheckSavedScheduleAsync(_installedExecutable);
            SetEnabled(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus("ScheduleLoadFailed");
            await AppActivityLog.RecordAsync("updates", "schedule-load-failed");
        }
    }

    private async Task CheckSavedScheduleAsync(string executablePath)
    {
        try
        {
            var state = await new DailyChatGptSchedule(executablePath).ReadStateAsync(CancellationToken.None);
            ShowStatus(state switch
            {
                DailyScheduleState.Inactive => "ScheduleInactive",
                DailyScheduleState.Conflict => "ScheduleConflict",
                _ => null
            });
            if (state is DailyScheduleState.Inactive or DailyScheduleState.Conflict)
                await AppActivityLog.RecordAsync("updates", state == DailyScheduleState.Inactive
                    ? "schedule-state-inactive" : "schedule-state-conflict");
        }
        catch (Exception error) when (IsScheduleError(error))
        {
            ShowStatus("ScheduleStatusFailed");
            await AppActivityLog.RecordAsync("updates", "schedule-state-failed");
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var selectedIndex = Mode.SelectedIndex;
        if (selectedIndex < 0)
            return;

        SetEnabled(false);
        RetrySchedule.Visibility = Visibility.Collapsed;
        var elapsed = Stopwatch.StartNew();
        var outcome = "completed";
        try
        {
            await AppActivityLog.RecordAsync("updates", "schedule-save-started");
            await UpdateSettings.SaveModeAsync(_choices[selectedIndex], CancellationToken.None);
            _savedModeIndex = selectedIndex;
            ShowStatus("ScheduleSaved");
        }
        catch (Exception error) when (IsScheduleError(error))
        {
            ShowStatus(error switch
            {
                DailySchedulePermissionException => "SchedulePermissionDenied",
                DailyScheduleConflictException => "ScheduleConflict",
                _ => "ScheduleFailed"
            });
            outcome = error switch
            {
                DailySchedulePermissionException => "access-denied",
                DailyScheduleConflictException => "conflict",
                _ => "failed"
            };
        }
        finally
        {
            Mode.SelectedIndex = _savedModeIndex;
            SetEnabled(true);
        }
        await AppActivityLog.Log.RecordElapsedAsync("updates", "schedule-save-" + outcome, elapsed);
    }

    private static bool IsScheduleError(Exception error) => error is IOException or COMException or UnauthorizedAccessException
        or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private void ShowStatus(string? key)
    {
        RetrySchedule.Visibility = key is "ScheduleLoadFailed" or "ScheduleStatusFailed"
            ? Visibility.Visible : Visibility.Collapsed;
        Status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = key is null ? "" : Strings.Get(key);
    }

    private void SetEnabled(bool enabled) => Mode.IsEnabled = Save.IsEnabled = enabled && _installedExecutable is not null;
}
