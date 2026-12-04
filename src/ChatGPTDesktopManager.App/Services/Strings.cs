using Microsoft.Windows.ApplicationModel.Resources;

namespace ChatGPTDesktopManager.App.Services;

internal static class Strings
{
    private static readonly Lazy<ResourceLoader> Loader = new(() => new ResourceLoader());

    public static string Get(string key) => Loader.Value.GetString(key.Replace('.', '/'));
}
