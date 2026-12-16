using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

// Only simulated package services are reachable. No MSIX is created, downloaded or handed to Windows.
internal sealed class TestPackages(Func<CancellationToken, Task<bool>> confirmClose, string directory) :
    IReleaseCatalog, IChatGptInstallation, IPackageDownloadService, IChatGptPackageInstaller
{
    private static readonly PackageRelease Offer = new(new Version(2, 0, 0, 0), PackageArchitecture.X64,
        PackageRelease.GetOfficialUri(PackageArchitecture.X64), 4096, PackageRelease.OfficialPublisher, PackageRelease.OfficialIdentity);
    private Version? _installed = new Version(1, 0, 0, 0);
    private int _checks;
    private int _downloads;
    internal int Opens { get; private set; }
    internal int Installs { get; private set; }
    internal int LocalInstalls { get; private set; }
    internal List<bool> Removals { get; } = [];

    internal InstallViewModel Model(Func<CancellationToken, Task<Version?>>? readInstalled = null) => new(
        _ => Task.FromResult(new ChatGptUpdateCoordinator(PackageArchitecture.X64, this, this, this, this, directory)),
        () => new MemoryStream(), new UninstallChatGpt(this), readInstalledVersion: readInstalled ?? GetInstalledVersionAsync,
        reinstall: async token => await confirmClose(token) ? PackageOperationStatus.Completed : PackageOperationStatus.Cancelled,
        installLocal: (path, _) =>
        {
            Require(path == Path.Combine(directory, "fixture.msix"), "Unexpected package picker path.");
            LocalInstalls++;
            _installed = Offer.Version;
            return Task.FromResult(new ChatGptInstallResult(PackageOperationStatus.Completed, _installed));
        });

    internal Task OpenAsync()
    {
        Opens++;
        return Task.CompletedTask;
    }

    internal Task<string?> PickAsync() => Task.FromResult<string?>(Path.Combine(directory, "fixture.msix"));

    public Task<Version?> GetInstalledVersionAsync(CancellationToken token) => Task.FromResult(_installed);

    public async Task<PackageRelease?> GetLatestAsync(PackageArchitecture architecture, CancellationToken token)
    {
        if (++_checks == 1)
            await Task.Delay(Timeout.Infinite, token);
        if (_checks > 2)
            throw new InvalidDataException("Simulated invalid metadata.");
        return Offer;
    }

    public async Task DownloadAsync(PackageRelease release, string path, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        Require(release == Offer && Path.GetDirectoryName(path) == directory, "Unexpected package transfer.");
        if (++_downloads == 1)
        {
            progress.Report(new(2048, Offer.Size, true));
            await Task.Delay(Timeout.Infinite, token);
        }
        progress.Report(new(Offer.Size, Offer.Size, false, PackageDownloadPhase.Verified));
    }

    public Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
        CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = null)
    {
        Require(release == Offer && _downloads == 2, "Unexpected deployment.");
        Installs++;
        _installed = release.Version;
        return Task.FromResult(PackageOperationStatus.Completed);
    }

    public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken)
    {
        Removals.Add(removeAppData);
        _installed = null;
        return Task.FromResult(PackageOperationStatus.Completed);
    }
}

public sealed partial class InstallPage
{
    internal HyperlinkButton DiagnosticAction => DiagnosticLink;

    internal async Task CheckPackageAsync(ControlActions input, TestPackages simulation, Action<string> observe)
    {
        await input.ClickAsync(OpenButton, "OpenInstalled", () => simulation.Opens == 1);
        await input.ClickAsync(CheckButton, "Checking", () => ViewModel.IsBusy && StopButton.IsEnabled &&
            ViewModel.StatusKey == "InstallChecking" && PackageProgress.IsIndeterminate);
        observe("PackageChecking");
        await input.ClickAsync(StopButton, "CancelCheck", () => !ViewModel.IsBusy && ViewModel.StatusKey == "PackageCancelled");
        await input.ClickAsync(CheckButton, "Offer", () => !ViewModel.IsBusy && InstallButton.IsEnabled &&
            ViewModel.StatusKey == "InstallAvailable");
        observe("PackageOffer");
        await input.ClickAsync(InstallButton, "Download", () => ViewModel.CanPauseDownload && ViewModel.Percent == 50 &&
            StopButton.Content?.ToString() == Strings.Get("PackagePause.Content"));
        observe("PackageTransfer");
        await input.ClickAsync(StopButton, "PauseTransfer", () => !ViewModel.IsBusy && ViewModel.IsDownloadPaused &&
            simulation.Installs == 0 && InstallButton.Content?.ToString() == Strings.Get("PackageResume.Content"));
        await input.ClickAsync(InstallButton, "ResumeTransfer", () => !ViewModel.IsBusy && ViewModel.StatusKey == "PackageCompleted" &&
            simulation.Installs == 1 && !ViewModel.HasInstallOffer);
        const string close = "PackageCloseTitle";
        await input.AnswerAsync(await input.OpenAsync(ReinstallButton, close), close, false,
            () => !ViewModel.IsBusy && ViewModel.StatusKey == "PackageCancelled");
        await input.AnswerAsync(await input.OpenAsync(ReinstallButton, close), close, true,
            () => !ViewModel.IsBusy && ViewModel.StatusKey == "PackageReinstalled");

        const string uninstall = "PackageUninstallTitle";
        const string cleanup = "PackageCleanupTitle";
        const string local = "PackageLocalTitle";
        async Task<ContentDialog> UninstallDialogAsync(bool remove)
        {
            var dialog = await input.OpenAsync(UninstallButton, uninstall);
            var box = Children(dialog).OfType<CheckBox>().Single(b => ControlActions.Id(b) == "Cleanup");
            Require(box.IsChecked == false, "The default must preserve data.");
            if (remove)
                await input.ToggleAsync(box, "OptIntoCleanup", () => box.IsChecked == true &&
                    dialog.PrimaryButtonText == Strings.Get("PackageCleanupContinue"));
            return dialog;
        }

        await input.AnswerAsync(await UninstallDialogAsync(false), uninstall, false,
            () => simulation.Removals.Count == 0 && ViewModel.IsInstalled);
        await input.AnswerAsync(await UninstallDialogAsync(true), uninstall, true, () => true, nextDialog: true);
        await input.AnswerAsync(await input.DialogAsync(cleanup), cleanup, false,
            () => simulation.Removals.Count == 0 && ViewModel.IsInstalled);
        await input.AnswerAsync(await UninstallDialogAsync(false), uninstall, true, () => !ViewModel.IsBusy &&
            simulation.Removals.SequenceEqual([false]) && !ViewModel.IsInstalled);
        observe("PackageRemoved");
        await input.AnswerAsync(await input.OpenAsync(LocalButton, local), local, false, () => !_choosingLocal &&
            !ViewModel.IsInstalled && simulation.LocalInstalls == 0);
        await input.AnswerAsync(await input.OpenAsync(LocalButton, local), local, true, () => !_choosingLocal &&
            ViewModel.IsInstalled && simulation.LocalInstalls == 1);
        await input.AnswerAsync(await UninstallDialogAsync(true), uninstall, true, () => true, nextDialog: true);
        await input.AnswerAsync(await input.DialogAsync(cleanup), cleanup, true, () => !ViewModel.IsBusy &&
            simulation.Removals.SequenceEqual([false, true]) && !ViewModel.IsInstalled);
        await input.ClickAsync(CheckButton, "InvalidMetadata", () => !ViewModel.IsBusy && ViewModel.StatusKey == "InstallSourceInvalid"
            && DiagnosticLink.Visibility == Visibility.Visible);
        observe("PackageInvalid");
    }
}
