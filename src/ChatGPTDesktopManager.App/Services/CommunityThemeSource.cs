using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Windows.Community;

namespace ChatGPTDesktopManager.App.Services;

internal sealed record CommunityThemeSource(string Name, Uri CatalogUri, Uri DownloadRoot)
{
    // Set only after a fixed source is approved and publishes the new theme schema.
    public static CommunityThemeSource? Approved { get; } = null;

    public CommunityThemeDownloadService CreateService(IThemeArchiveImporter importer, IThemeStore store)
    {
        var endpoint = new CommunityThemeEndpoint(CatalogUri);
        return new CommunityThemeDownloadService(Name, DownloadRoot, endpoint, endpoint, importer, store,
            TimeProvider.System);
    }
}
