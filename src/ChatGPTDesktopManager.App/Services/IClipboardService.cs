namespace ChatGPTDesktopManager.App.Services;

public interface IClipboardService
{
    Task<bool> SetTextAsync(string text, CancellationToken cancellationToken);
}
