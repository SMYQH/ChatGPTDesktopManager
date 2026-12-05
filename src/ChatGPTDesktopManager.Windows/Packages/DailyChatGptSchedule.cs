using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class DailySchedulePermissionException(Exception cause)
    : UnauthorizedAccessException("Windows Task Scheduler denied this change.", cause);

public sealed class DailyScheduleConflictException()
    : InvalidOperationException("A different task already uses the manager's schedule name.");

public enum DailyScheduleState { Inactive, Active, Conflict }

public sealed class DailyChatGptSchedule(string executablePath)
{
    private const string TaskPrefix = "ChatGPTDesktopManager-";
    private const string UpdateArgument = "--scheduled-chatgpt-update";
    private const int CreateTask = 2;
    private const int UpdateTask = 4;
    private const int DailyTrigger = 2;
    private const int TaskNotFound = unchecked((int)0x80070002);

    public Task<DailyScheduleState> ReadStateAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var sid = GetUserSid();
        dynamic service = CreateScheduler();
        dynamic? folder = null;
        object? task = null;
        object? definition = null;
        try
        {
            service.Connect();
            folder = service.GetFolder("\\");
            task = FindTask((object)folder, TaskPrefix + sid);
            if (task is not null)
                definition = ((dynamic)task).Definition;
            return ReadDefinitionState(definition, executablePath, sid);
        }
        finally
        {
            if (definition is not null) Marshal.ReleaseComObject(definition);
            if (task is not null) Marshal.ReleaseComObject(task);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(service);
        }
    }, cancellationToken);

    public Task ApplyAsync(ChatGptUpdateMode mode, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var sid = GetUserSid();
        var name = TaskPrefix + sid;
        dynamic service = CreateScheduler();
        dynamic? folder = null;
        dynamic? definition = null;
        object? existing = null;
        try
        {
            service.Connect();
            folder = service.GetFolder("\\");
            existing = FindTask((object)folder, name);
            if (existing is not null && !OwnsTask(existing, executablePath, sid))
            {
                if (mode != ChatGptUpdateMode.Manual)
                    throw new DailyScheduleConflictException();
                return;
            }

            if (mode == ChatGptUpdateMode.Manual)
            {
                if (existing is not null)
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
            var trigger = definition.Triggers.Create(DailyTrigger);
            trigger.StartBoundary = DateTime.Today.AddHours(12).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            trigger.DaysInterval = 1;
            var action = definition.Actions.Create(0);
            action.Path = executablePath;
            action.Arguments = UpdateArgument;
            folder.RegisterTaskDefinition(name, definition, existing is null ? CreateTask : UpdateTask, sid, null, 3);
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070005))
        {
            throw new DailySchedulePermissionException(error);
        }
        finally
        {
            if (definition is not null) Marshal.ReleaseComObject(definition);
            if (existing is not null) Marshal.ReleaseComObject(existing);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(service);
        }
    }, cancellationToken);

    public static void RemoveForInstallation(string executablePath)
    {
        dynamic service = CreateScheduler();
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

                    if (OwnsTask((object)task, executablePath, name[TaskPrefix.Length..]))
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

    private static object CreateScheduler() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;

    private static string GetUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("The current user could not be identified.");
    }

    internal static object? FindTask(object folder, string name)
    {
        try
        {
            return ((dynamic)folder).GetTask(name);
        }
        catch (Exception error) when (error.HResult == TaskNotFound)
        {
            return null;
        }
    }

    private static bool OwnsTask(object task, string executablePath, string sid)
    {
        object definition = ((dynamic)task).Definition;
        try
        {
            return OwnsTaskDefinition(definition, executablePath, sid);
        }
        finally
        {
            Marshal.ReleaseComObject(definition);
        }
    }

    internal static DailyScheduleState ReadDefinitionState(object? definition, string executablePath, string sid)
    {
        if (definition is null)
            return DailyScheduleState.Inactive;
        if (!OwnsTaskDefinition(definition, executablePath, sid))
            return DailyScheduleState.Conflict;

        dynamic settings = ((dynamic)definition).Settings;
        try
        {
            return (bool)settings.Enabled && HasDailyTrigger(definition)
                ? DailyScheduleState.Active : DailyScheduleState.Inactive;
        }
        finally
        {
            Marshal.ReleaseComObject(settings);
        }
    }

    private static bool HasDailyTrigger(object definition)
    {
        dynamic triggers = ((dynamic)definition).Triggers;
        try
        {
            int count = triggers.Count;
            for (var index = 1; index <= count; index++)
            {
                dynamic trigger = triggers[index];
                try
                {
                    if ((int)trigger.Type == DailyTrigger && (bool)trigger.Enabled && (int)trigger.DaysInterval == 1)
                        return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(trigger);
                }
            }
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(triggers);
        }
    }

    internal static bool OwnsTaskDefinition(object definition, string executablePath, string sid)
    {
        dynamic actions = ((dynamic)definition).Actions;
        dynamic? action = null;
        try
        {
            if ((int)actions.Count != 1)
                return false;

            action = actions[1];
            return (int)action.Type == 0
                && string.Equals((string)action.Path, executablePath, StringComparison.OrdinalIgnoreCase)
                && (string)action.Arguments == UpdateArgument
                && MatchesPrincipal(definition, sid);
        }
        finally
        {
            if (action is not null) Marshal.ReleaseComObject(action);
            Marshal.ReleaseComObject(actions);
        }
    }

    private static bool MatchesPrincipal(object definition, string sid)
    {
        dynamic principal = ((dynamic)definition).Principal;
        try
        {
            string? account = principal.UserId;
            if (string.IsNullOrWhiteSpace(account))
                return false;
            if (account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
                return string.Equals(account, sid, StringComparison.OrdinalIgnoreCase);

            return new NTAccount(account).Translate(typeof(SecurityIdentifier)).Value == sid;
        }
        catch (SystemException error) when (error is IdentityNotMappedException or ArgumentException
            || error.GetType() == typeof(SystemException))
        {
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(principal);
        }
    }

    internal static void DeleteTaskIfPresent(object folder, string name)
    {
        try
        {
            ((dynamic)folder).DeleteTask(name, 0);
        }
        catch (Exception error) when (error.HResult == TaskNotFound)
        {
            // No task was registered for this user.
        }
    }
}
