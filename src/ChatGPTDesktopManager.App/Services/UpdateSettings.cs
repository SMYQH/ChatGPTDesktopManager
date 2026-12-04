using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using Windows.ApplicationModel;

namespace ChatGPTDesktopManager.App.Services;

internal static class UpdateSettings
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ChatGPTDesktopManager");

    public static LocalDownloadSettings Store { get; } = new(DataDirectory);

    public static bool CanSchedule()
    {
        try
        {
            var package = Package.Current;
            return package.Id.Name == "ChatGPTDesktopManager" && !package.IsDevelopmentMode
                && package.SignatureKind != PackageSignatureKind.None;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            return false;
        }
    }

    public static Task SaveModeAsync(ChatGptUpdateMode mode, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (mode != ChatGptUpdateMode.Manual && !CanSchedule())
            throw new InvalidOperationException("A signed manager installation is required for scheduled updates.");

        using var operation = Store.AcquirePackageOperation();
        var schedule = new DailyChatGptSchedule();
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
