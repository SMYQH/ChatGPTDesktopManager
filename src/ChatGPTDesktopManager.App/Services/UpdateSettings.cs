using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.App.Services;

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
