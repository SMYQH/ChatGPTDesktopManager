using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ChatGPTDesktopManager.App.Services;

internal static class ScheduledChatGptUpdate
{
    public static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (!UpdateSettings.CanSchedule())
            return 1;

        string? activity = null;
        try
        {
            using var operation = UpdateSettings.Store.AcquirePackageOperation();
            var preferences = await UpdateSettings.Store.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (preferences.ChatGptMode == ChatGptUpdateMode.Manual)
                return 0;

            activity = "scheduled-failed";
            var coordinator = new WindowsPackageServices(diagnostics: AppActivityLog.Log).CreateCoordinator(preferences.Downloads.CacheDirectory,
                preferences.Downloads.ResumeAfterRestart);
            var current = await coordinator.CheckForInstalledUpdateAsync(cancellationToken).ConfigureAwait(false);
            if (current.Failure != ChatGptReleaseCheckFailure.None)
            {
                activity = current.Failure switch
                {
                    ChatGptReleaseCheckFailure.SourceUnavailable => "scheduled-source-unavailable",
                    ChatGptReleaseCheckFailure.TimedOut => "scheduled-timeout",
                    _ => "scheduled-invalid-metadata"
                };
                return 1;
            }
            if (current.Installed is null || !current.CanInstall || current.Available is not { } release)
            {
                activity = "scheduled-no-update";
                return 0;
            }

            if (preferences.ChatGptMode == ChatGptUpdateMode.NotifyDaily
                || !(await ChatGptProcesses.ReadAsync(cancellationToken).ConfigureAwait(false)).HasExited)
            {
                activity = "scheduled-deferred";
                return Show("ScheduledUpdateAvailable");
            }

            var result = await coordinator.UpdateInstalledAsync(release, NoProgress.Instance, cancellationToken,
                async token => (await ChatGptProcesses.ReadAsync(token).ConfigureAwait(false)).HasExited)
                .ConfigureAwait(false);
            if (result.Status is PackageOperationStatus.AlreadyCurrent or PackageOperationStatus.NotInstalled)
            {
                activity = "scheduled-no-update";
                return 0;
            }

            var installed = result.Status == PackageOperationStatus.Completed;
            activity = result.Status switch
            {
                PackageOperationStatus.Completed => "scheduled-installed",
                PackageOperationStatus.Busy => "scheduled-deferred",
                PackageOperationStatus.InvalidPackage => "scheduled-invalid-package",
                PackageOperationStatus.AccessDenied => "scheduled-access-denied",
                PackageOperationStatus.SourceChanged => "scheduled-source-changed",
                PackageOperationStatus.InsufficientSpace => "scheduled-insufficient-space",
                _ => "scheduled-failed"
            };
            return Show(installed ? "ScheduledUpdateInstalled" : "ScheduledUpdateAvailable");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or COMException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            activity ??= "scheduled-failed";
            return 1;
        }
        finally
        {
            if (activity is not null)
                await AppActivityLog.RecordAsync("updates", activity).ConfigureAwait(false);
        }
    }

    private static int Show(string key)
    {
        var toast = new AppNotificationBuilder().AddText(Strings.Get("AppTitle")).AddText(Strings.Get(key)).BuildNotification();
        var notifications = AppNotificationManager.Default;
        notifications.Register();
        try
        {
            notifications.Show(toast);
            return toast.Id == 0 ? 1 : 0;
        }
        finally
        {
            notifications.Unregister();
        }
    }

    private sealed class NoProgress : IProgress<DownloadProgress>
    {
        public static NoProgress Instance { get; } = new();
        public void Report(DownloadProgress value) { }
    }
}
