using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Application.Appearance;

/// <summary>Remembers the last applied palette. A null value keeps ChatGPT's own colors.</summary>
public interface IThemePaletteStore
{
    Task<ThemePalette?> ReadPaletteAsync(CancellationToken cancellationToken);
    Task WritePaletteAsync(ThemePalette? palette, CancellationToken cancellationToken);
}
