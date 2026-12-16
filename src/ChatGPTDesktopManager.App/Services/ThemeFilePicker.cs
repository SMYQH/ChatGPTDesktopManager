using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;

namespace ChatGPTDesktopManager.App.Services;

public interface IThemeFilePicker
{
    Task<(Stream Content, string Name)?> OpenAsync(bool wallpaper);
}

public sealed class ThemeFilePicker(WindowId windowId) : IThemeFilePicker
{
    public async Task<(Stream Content, string Name)?> OpenAsync(bool wallpaper)
    {
        var picker = new FileOpenPicker(windowId);
        foreach (var extension in wallpaper ? new[] { ".png", ".jpg", ".jpeg" } : [".zip"])
            picker.FileTypeFilter.Add(extension);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return null;

        var path = file.Path;
        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl))
            name = Strings.Get("ThemeWallpaperName");

        var input = await Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true));
        return (input, name);
    }
}
