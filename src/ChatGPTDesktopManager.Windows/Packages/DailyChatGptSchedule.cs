using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class DailySchedulePermissionException(Exception cause)
    : UnauthorizedAccessException("Windows Task Scheduler denied this change.", cause);

public sealed class DailyChatGptSchedule(string executablePath)
{
    private const string TaskPrefix = "ChatGPTDesktopManager-";
    private const string UpdateArgument = "--scheduled-chatgpt-update";

    public Task ApplyAsync(ChatGptUpdateMode mode, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The current user could not be identified.");
        var name = TaskPrefix + sid;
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

            if (!Path.IsPathFullyQualified(executablePath) || !File.Exists(executablePath))
                throw new InvalidOperationException("The installed manager executable is unavailable.");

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
            action.Path = executablePath;
            action.Arguments = UpdateArgument;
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

    public static void RemoveForInstallation(string executablePath)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        dynamic? folder = null;
        dynamic? tasks = null;
        try
        {
            service.Connect();
            folder = service.GetFolder("\\");
            tasks = folder.GetTasks(1);
            for (int index = tasks.Count; index > 0; index--)
            {
                dynamic task = tasks[index];
                try
                {
                    string name = task.Name;
                    if (!name.StartsWith(TaskPrefix + "S-1-", StringComparison.Ordinal))
                        continue;

                    dynamic actions = task.Definition.Actions;
                    if ((int)actions.Count == 1 && (int)actions[1].Type == 0
                        && string.Equals((string)actions[1].Path, executablePath, StringComparison.OrdinalIgnoreCase)
                        && (string)actions[1].Arguments == UpdateArgument)
                        DeleteTaskIfPresent((object)folder, name);
                }
                finally
                {
                    Marshal.ReleaseComObject(task);
                }
            }
        }
        finally
        {
            if (tasks is not null) Marshal.ReleaseComObject(tasks);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(service);
        }
    }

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
