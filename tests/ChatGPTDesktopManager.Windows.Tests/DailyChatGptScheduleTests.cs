using System.Runtime.InteropServices;
using System.Security.Principal;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class DailyChatGptScheduleTests
{
    private const string ManagerPath = @"C:\Program Files\ChatGPT Desktop Manager\ChatGPTDesktopManager.App.exe";
    private const string ScheduledUpdate = "--scheduled-chatgpt-update";
    private const string ScheduleUser = "S-1-5-19";

    [Fact]
    public void RemovingAnAbsentTaskIsIdempotent()
    {
        var name = $"ChatGPTDesktopManager-validation-{Guid.NewGuid():N}";
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        dynamic? folder = null;
        try
        {
            service.Connect();
            folder = service.GetFolder("\\");
            var error = Assert.ThrowsAny<Exception>(() => { _ = folder.GetTask(name); });
            Assert.Equal(unchecked((int)0x80070002), error.HResult);
            Assert.Null(DailyChatGptSchedule.FindTask((object)folder, name));
            Assert.Equal(DailyScheduleState.Inactive, DailyChatGptSchedule.ReadDefinitionState(null, ManagerPath, ScheduleUser));

            DailyChatGptSchedule.DeleteTaskIfPresent((object)folder, name);
            DailyChatGptSchedule.DeleteTaskIfPresent((object)folder, name);
        }
        finally
        {
            if (folder is not null)
                Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(service);
        }
    }

    [Theory]
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Active)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, false, DailyScheduleState.Inactive)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Inactive, 0)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Inactive, 1, false)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Inactive, 2)]
    [InlineData(@"c:\program files\chatgpt desktop manager\chatgptdesktopmanager.app.exe", ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Active)]
    [InlineData(@"C:\Other\ChatGPTDesktopManager.App.exe", ScheduledUpdate, 1, ScheduleUser, true, DailyScheduleState.Conflict)]
    [InlineData(ManagerPath, "--other-action", 1, ScheduleUser, false, DailyScheduleState.Conflict)]
    [InlineData(ManagerPath, ScheduledUpdate, 2, ScheduleUser, true, DailyScheduleState.Conflict)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, "S-1-5-18", true, DailyScheduleState.Conflict)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, null, true, DailyScheduleState.Conflict)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, "account-name", true, DailyScheduleState.Active)]
    public void Recognizes_only_the_managers_single_update_action_for_the_expected_user(
        string path, string arguments, int count, string? principalId, bool enabled, DailyScheduleState expected,
        int daysInterval = 1, bool triggerEnabled = true)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        dynamic? definition = null;
        dynamic? principal = null;
        dynamic? actions = null;
        dynamic? settings = null;
        dynamic? triggers = null;
        try
        {
            service.Connect();
            definition = service.NewTask(0);
            settings = definition.Settings;
            settings.Enabled = enabled;
            if (daysInterval > 0)
            {
                triggers = definition.Triggers;
                dynamic trigger = triggers.Create(2);
                try
                {
                    trigger.StartBoundary = "2026-12-05T12:00:00";
                    trigger.DaysInterval = (short)daysInterval;
                    trigger.Enabled = triggerEnabled;
                }
                finally
                {
                    Marshal.ReleaseComObject(trigger);
                }
            }
            principal = definition.Principal;
            if (principalId is not null)
            {
                principal.UserId = principalId == "account-name"
                    ? new SecurityIdentifier(ScheduleUser).Translate(typeof(NTAccount)).Value : principalId;
            }
            actions = definition.Actions;
            for (var index = 0; index < count; index++)
            {
                dynamic action = actions.Create(0);
                try
                {
                    action.Path = path;
                    action.Arguments = arguments;
                }
                finally
                {
                    Marshal.ReleaseComObject(action);
                }
            }

            Assert.Equal(expected != DailyScheduleState.Conflict,
                DailyChatGptSchedule.OwnsTaskDefinition((object)definition, ManagerPath, ScheduleUser));
            Assert.Equal(expected, DailyChatGptSchedule.ReadDefinitionState((object)definition, ManagerPath, ScheduleUser));
        }
        finally
        {
            if (triggers is not null) Marshal.ReleaseComObject(triggers);
            if (settings is not null) Marshal.ReleaseComObject(settings);
            if (actions is not null) Marshal.ReleaseComObject(actions);
            if (principal is not null) Marshal.ReleaseComObject(principal);
            if (definition is not null) Marshal.ReleaseComObject(definition);
            Marshal.ReleaseComObject(service);
        }
    }
}
