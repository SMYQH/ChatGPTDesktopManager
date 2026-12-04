using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

public interface IChatGptRendererSession
{
    event EventHandler? ConnectionLost;
    CdpPortStatus PortStatus { get; }
    Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken);
    Task<bool> SetThemeAsync(ValidatedTheme? theme, CancellationToken cancellationToken);
    Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken);
}
