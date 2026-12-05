using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace ChatGPTDesktopManager.App.Services;

internal sealed class WinUiClipboardService : IClipboardService
{
    public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            return Task.FromResult(true);
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
        {
            return Task.FromResult(false);
        }
    }
}
