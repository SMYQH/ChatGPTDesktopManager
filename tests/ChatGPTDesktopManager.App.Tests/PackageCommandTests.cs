using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class PackageCommandTests
{
    [Fact]
    public void Silent_install_distinguishes_an_empty_catalog_from_a_failed_check()
    {
        var empty = new ChatGptReleaseStatus(null, null);
        Assert.Equal("installed= available= failure=None", PackageCommand.FormatCheck(empty));
        Assert.Equal("installed= available= failure=NoRelease", PackageCommand.FormatCheck(empty, requireRelease: true));
        var timeout = empty with { Failure = ChatGptReleaseCheckFailure.TimedOut };
        Assert.Equal("installed= available= failure=TimedOut", PackageCommand.FormatCheck(timeout, requireRelease: true));
    }

    [Fact]
    public void Check_output_appends_only_classified_network_fields_to_the_existing_format()
    {
        var original = new ChatGptReleaseStatus(new Version(26, 12, 5, 0), null, ChatGptReleaseCheckFailure.SourceUnavailable);
        const string line = "installed=26.12.5.0 available= failure=SourceUnavailable";
        Assert.Equal(line, PackageCommand.FormatCheck(original));
        var status = new HttpRequestException("https://invalid.test/?token=private", null, System.Net.HttpStatusCode.Forbidden);
        var dns = new HttpRequestException(HttpRequestError.NameResolutionError, "private");
        Assert.Equal(line + " http-status=403", PackageCommand.FormatCheck(original with { NetworkError = NetworkFailure.From(status) }));
        Assert.Equal(line + " network=dns", PackageCommand.FormatCheck(original with { NetworkError = NetworkFailure.From(dns) }));
    }

    [Theory]
    [InlineData(ChatGptReleaseCheckFailure.None, "completed")]
    [InlineData(ChatGptReleaseCheckFailure.SourceUnavailable, "source-unavailable")]
    [InlineData(ChatGptReleaseCheckFailure.InvalidMetadata, "invalid-metadata")]
    [InlineData(ChatGptReleaseCheckFailure.TimedOut, "timeout")]
    public void Check_outcomes_match_across_interactive_scheduled_and_command_line_runs(
        ChatGptReleaseCheckFailure failure, string expected) => Assert.Equal(expected, failure.DiagnosticOutcome());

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
