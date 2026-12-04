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

        try
        {
            using var operation = UpdateSettings.Store.AcquirePackageOperation();
            var preferences = await UpdateSettings.Store.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (preferences.ChatGptMode == ChatGptUpdateMode.Manual)
                return 0;

            var coordinator = new WindowsPackageServices().CreateCoordinator(preferences.Downloads.CacheDirectory,
                preferences.Downloads.ResumeAfterRestart);
            var current = await coordinator.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (current.Installed is null || !current.CanInstall || current.Available is not { } release)
                return 0;

            if (preferences.ChatGptMode == ChatGptUpdateMode.NotifyDaily
                || !HasSpace(preferences.Downloads.CacheDirectory, release.Size)
                || !(await ChatGptProcesses.ReadAsync(cancellationToken).ConfigureAwait(false)).HasExited)
                return Show("ScheduledUpdateAvailable");

            var result = await coordinator.InstallAsync(release, NoProgress.Instance, cancellationToken,
                async token => (await ChatGptProcesses.ReadAsync(token).ConfigureAwait(false)).HasExited)
                .ConfigureAwait(false);
            return Show(result is PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent
                ? "ScheduledUpdateInstalled" : "ScheduledUpdateAvailable");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or COMException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            return 1;
        }
    }

    private static bool HasSpace(string cache, long size) =>
        new DriveInfo(Path.GetPathRoot(cache)!).AvailableFreeSpace >= size
        && new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace >= size * 2;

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
