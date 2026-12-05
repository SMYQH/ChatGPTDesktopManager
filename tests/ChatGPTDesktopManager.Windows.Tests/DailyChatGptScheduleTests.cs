using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class DailyChatGptScheduleTests
{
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
}
