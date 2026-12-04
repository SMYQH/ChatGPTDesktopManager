using System.Xml.Linq;

namespace ChatGPTDesktopManager.Architecture.Tests;

public sealed class NotificationManifestTests
{
    [Fact]
    public void Notification_activation_targets_the_packaged_manager()
    {
        var manifest = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Package.appxmanifest"));
        XNamespace desktop = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";
        XNamespace com = "http://schemas.microsoft.com/appx/manifest/com/windows10";

        var toast = Assert.Single(manifest.Descendants(desktop + "ToastNotificationActivation"));
        var server = Assert.Single(manifest.Descendants(com + "ExeServer"));
        var classId = (string?)Assert.Single(server.Elements(com + "Class")).Attribute("Id");

        Assert.True(Guid.TryParse(classId, out _));
        Assert.Equal(classId, (string?)toast.Attribute("ToastActivatorCLSID"));
        Assert.Equal("ChatGPTDesktopManager.App.exe", (string?)server.Attribute("Executable"));
        Assert.Equal("----AppNotificationActivated:", (string?)server.Attribute("Arguments"));
    }
}
