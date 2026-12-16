using System.Collections.ObjectModel;

namespace ChatGPTDesktopManager.Core.Appearance;

/// <summary>Opaque sRGB colors shared by the local preview and the renderer.</summary>
public readonly record struct PaletteColors(uint Surface, uint Glow, uint Ink, uint Accent, uint Selection);

/// <summary>Only the manager can define a palette. An archive cannot add selectors or colors to this list.</summary>
public sealed class ThemePalette
{
    private ThemePalette(string id, PaletteColors light, PaletteColors dark) =>
        (Id, Light, Dark) = (id, light, dark);

    public string Id { get; }
    public PaletteColors Light { get; }
    public PaletteColors Dark { get; }

    public static ThemePalette Tidepool { get; } = new("tidepool",
        new(0xF2FAF8, 0xB9E8DA, 0x123C3B, 0x006D68, 0xB6E4DC),
        new(0x101F25, 0x184548, 0xD5F5EE, 0x65DEC9, 0x23534F));

    public static ThemePalette Iris { get; } = new("iris",
        new(0xF7F6FE, 0xD9D2FF, 0x2E294E, 0x5740B3, 0xDCD5FD),
        new(0x1C1A2B, 0x3C315E, 0xF0ECFF, 0xBEACFF, 0x493F71));

    public static ThemePalette Ember { get; } = new("ember",
        new(0xFFF8F0, 0xF8D3B4, 0x462A26, 0xA33D1F, 0xFBD7C1),
        new(0x261D20, 0x53312B, 0xFFECE1, 0xFFAC7C, 0x663A2D));

    public static ReadOnlyCollection<ThemePalette> All { get; } = Array.AsReadOnly([Tidepool, Iris, Ember]);
}
