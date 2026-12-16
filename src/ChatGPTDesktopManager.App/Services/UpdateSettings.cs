using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.App.Services;

internal interface IUpdateSchedule
{
    bool CanChange { get; }
    Task<ChatGptUpdateMode> LoadAsync();
    Task<DailyScheduleState> ReadStateAsync();
    Task SaveAsync(ChatGptUpdateMode mode);
}

internal sealed class LocalUpdateSchedule : IUpdateSchedule
{
    public bool CanChange => UpdateSettings.CanSchedule();

    public async Task<ChatGptUpdateMode> LoadAsync() =>
        (await Task.Run(() => UpdateSettings.Store.ReadAsync(CancellationToken.None))).ChatGptMode;

    public Task<DailyScheduleState> ReadStateAsync() =>
        new DailyChatGptSchedule(ManagerDeployment.InstalledExecutable ??
            throw new InvalidOperationException("Scheduling requires an installed manager."))
            .ReadStateAsync(CancellationToken.None);

    public Task SaveAsync(ChatGptUpdateMode mode) => UpdateSettings.SaveModeAsync(mode, CancellationToken.None);
}

internal static class UpdateSettings
{
    public static string DataDirectory => ManagerDeployment.DataDirectory;

    public static LocalDownloadSettings Store { get; } = new(DataDirectory);

    public static bool CanSchedule() => ManagerDeployment.InstalledExecutable is not null;

    public static Task SaveModeAsync(ChatGptUpdateMode mode, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (ManagerDeployment.InstalledExecutable is not { } executable)
            throw new InvalidOperationException("Install the manager with Setup.exe to use scheduled updates.");

        using var operation = Store.AcquirePackageOperation();
        var schedule = new DailyChatGptSchedule(executable);
        var previous = await Store.ReadAsync(cancellationToken).ConfigureAwait(false);
        await schedule.ApplyAsync(mode, cancellationToken).ConfigureAwait(false);
        try
        {
            await Store.SaveUpdateModeAsync(previous with { ChatGptMode = mode }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await schedule.ApplyAsync(previous.ChatGptMode, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }, cancellationToken);
}
