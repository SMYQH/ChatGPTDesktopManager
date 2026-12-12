using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Packages;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class PackageCommandTests
{
    [Fact]
    public void Language_selection_round_trips_and_ignores_unrecognized_content()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new LanguageSettings(root.FullName);
            Assert.Equal("", settings.Read());
            settings.Save("en-US");
            Assert.Equal("en-US", settings.Read());
            settings.Save("zh-Hans");
            Assert.Equal("zh-Hans", settings.Read());
            File.WriteAllText(Path.Combine(root.FullName, "language.txt"), "unrecognized");
            Assert.Equal("", settings.Read());
            settings.Save("");
            Assert.Equal("", settings.Read());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("--install")]
    [InlineData("--install --force-close")]
    [InlineData("--install --silent --unknown")]
    [InlineData("--install --silent --local-msix=")]
    [InlineData("--install --silent --pkg-dir=abc --local-msix=def")]
    [InlineData("--install --silent --silent")]
    [InlineData("--check --force-close")]
    public void Invalid_options_never_start_an_install(string command)
    {
        Assert.Null(PackageCommand.Parse(command.Split(' ')));
    }

    [Fact]
    public void Silent_install_requires_explicit_shutdown_consent()
    {
        var parsed = PackageCommand.Parse(["--install", "--silent", @"--local-msix=C:\test dir\app.msix"]);
        Assert.Equal(@"C:\test dir\app.msix", parsed!.LocalPath);
        Assert.False(parsed.ForceClose);
        Assert.True(PackageCommand.Parse(["--install", "--silent", "--force-close"])!.ForceClose);
    }

    [Theory]
    [InlineData(PackageOperationStatus.RegistrationPending, 2)]
    [InlineData(PackageOperationStatus.AccessDenied, 2)]
    [InlineData(PackageOperationStatus.Completed, 0)]
    [InlineData(PackageOperationStatus.Failed, 1)]
    public void Exit_code_distinguishes_user_action_from_success(PackageOperationStatus status, int code) =>
        Assert.Equal(code, PackageCommand.ExitCode(status));
}
