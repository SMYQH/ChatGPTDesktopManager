namespace ChatGPTDesktopManager.Application.Packages;

public sealed class UninstallChatGpt(IChatGptPackageInstaller installer)
{
    public Task<PackageOperationStatus> ExecuteAsync(bool removeAppData, bool cleanupConfirmed,
        CancellationToken cancellationToken) =>
        removeAppData && !cleanupConfirmed
            ? Task.FromResult(PackageOperationStatus.Cancelled)
            : installer.UninstallAsync(removeAppData, cancellationToken);
}
