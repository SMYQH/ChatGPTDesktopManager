using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class DailySchedulePermissionException(Exception cause)
    : UnauthorizedAccessException("Windows Task Scheduler denied this change.", cause);

public sealed class DailyChatGptSchedule
{
    private const string Alias = "ChatGPTDesktopManager.exe";

    public Task ApplyAsync(ChatGptUpdateMode mode, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The current user could not be identified.");
        var name = "ChatGPTDesktopManager-" + sid;
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        dynamic? folder = null;
        dynamic? definition = null;
        try
        {
            service.Connect();
            folder = service.GetFolder("\\");
            if (mode == ChatGptUpdateMode.Manual)
            {
                DeleteTaskIfPresent((object)folder, name);
                return;
            }

            var aliasPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", Alias);
            if (!File.Exists(aliasPath))
                throw new InvalidOperationException("The packaged app execution alias is unavailable.");

            definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "ChatGPT Desktop Manager";
            definition.Principal.UserId = sid;
            definition.Principal.LogonType = 3;
            definition.Principal.RunLevel = 0;
            definition.Settings.StartWhenAvailable = true;
            definition.Settings.ExecutionTimeLimit = "PT45M";
            definition.Settings.MultipleInstances = 2;
            var trigger = definition.Triggers.Create(2);
            trigger.StartBoundary = DateTime.Today.AddHours(12).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            trigger.DaysInterval = 1;
            var action = definition.Actions.Create(0);
            action.Path = aliasPath;
            action.Arguments = "--scheduled-chatgpt-update";
            folder.RegisterTaskDefinition(name, definition, 6, sid, null, 3);
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070005))
        {
            throw new DailySchedulePermissionException(error);
        }
        finally
        {
            if (definition is not null) Marshal.ReleaseComObject(definition);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(service);
        }
    }, cancellationToken);

    internal static void DeleteTaskIfPresent(object folder, string name)
    {
        try
        {
            ((dynamic)folder).DeleteTask(name, 0);
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070002))
        {
            // No task was registered for this user.
        }
    }
}
