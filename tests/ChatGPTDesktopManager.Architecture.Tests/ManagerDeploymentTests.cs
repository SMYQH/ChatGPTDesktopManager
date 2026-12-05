using System.Xml.Linq;

namespace ChatGPTDesktopManager.Architecture.Tests;

public sealed class ManagerDeploymentTests
{
    [Fact]
    public void The_manager_builds_an_unpackaged_app_with_its_own_windows_runtime()
    {
        var project = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ProjectGraph",
            "ChatGPTDesktopManager.App.csproj"));

        Assert.Equal("None", Assert.Single(project.Descendants("WindowsPackageType")).Value);
        Assert.Equal("true", Assert.Single(project.Descendants("WindowsAppSDKSelfContained")).Value);
        Assert.Empty(project.Descendants("AppxPackageSigningEnabled"));
        Assert.Empty(project.Descendants("EnableMsixTooling"));
    }
}
