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
    [InlineData(ManagerPath, ScheduledUpdate, 1, ScheduleUser, true)]
    [InlineData(@"c:\program files\chatgpt desktop manager\chatgptdesktopmanager.app.exe", ScheduledUpdate, 1, ScheduleUser, true)]
    [InlineData(@"C:\Other\ChatGPTDesktopManager.App.exe", ScheduledUpdate, 1, ScheduleUser, false)]
    [InlineData(ManagerPath, "--other-action", 1, ScheduleUser, false)]
    [InlineData(ManagerPath, ScheduledUpdate, 2, ScheduleUser, false)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, "S-1-5-18", false)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, null, false)]
    [InlineData(ManagerPath, ScheduledUpdate, 1, "account-name", true)]
    public void Recognizes_only_the_managers_single_update_action_for_the_expected_user(
        string path, string arguments, int count, string? principalId, bool expected)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        dynamic? definition = null;
        dynamic? principal = null;
        dynamic? actions = null;
        try
        {
            service.Connect();
            definition = service.NewTask(0);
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

            Assert.Equal(expected, DailyChatGptSchedule.OwnsTaskDefinition((object)definition, ManagerPath, ScheduleUser));
        }
        finally
        {
            if (actions is not null) Marshal.ReleaseComObject(actions);
            if (principal is not null) Marshal.ReleaseComObject(principal);
            if (definition is not null) Marshal.ReleaseComObject(definition);
            Marshal.ReleaseComObject(service);
        }
    }
}
