using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Core.Appearance;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class AppearancePage
{
    private ElementTheme _swatchTheme;

    private void InitializePalettes()
    {
        AutomationProperties.SetName(PaletteChooser, Strings.Get("PaletteHeading.Text"));
        AutomationProperties.SetName(TidepoolPalette, Strings.Get("PaletteTidepool.Text"));
        AutomationProperties.SetName(IrisPalette, Strings.Get("PaletteIris.Text"));
        AutomationProperties.SetName(EmberPalette, Strings.Get("PaletteEmber.Text"));
        PaletteChooser.SelectionChanged += OnPaletteChanged;
        ActualThemeChanged += (_, _) => RefreshPaletteColors();
        RefreshPaletteColors();
    }

    private void OnPaletteChanged(object sender, SelectionChangedEventArgs args)
    {
        var index = PaletteChooser.SelectedIndex;
        if (index >= 0 && !ViewModel.IsBusy)
        {
            var palette = index == 0 ? null : ThemePalette.All[index - 1];
            if (ViewModel.SelectedPalette != palette)
                ViewModel.SelectedPalette = palette;
        }
    }

    private void RefreshPaletteColors()
    {
        if (_swatchTheme == ActualTheme && TidepoolSwatch.Fill is not null)
            return;
        _swatchTheme = ActualTheme;
        TidepoolSwatch.Fill = Brush(ColorsFor(ThemePalette.Tidepool).Accent);
        IrisSwatch.Fill = Brush(ColorsFor(ThemePalette.Iris).Accent);
        EmberSwatch.Fill = Brush(ColorsFor(ThemePalette.Ember).Accent);
        UpdatePalette();
    }

    private void UpdatePalette()
    {
        var selected = ViewModel.SelectedPalette;
        PaletteChooser.SelectedIndex = selected is null ? 0 : ThemePalette.All.IndexOf(selected) + 1;
        UpdatePreviewSurface();
        if (selected is null)
            return;

        var colors = ColorsFor(selected);
        var ink = Brush(colors.Ink);
        var accent = Brush(colors.Accent);
        SampleMark.Background = SampleSend.Background = SampleComposer.BorderBrush = accent;
        SampleSendIcon.Foreground = Brush(colors.Surface);
        SampleActive.Background = SampleMessage.Background = Brush(colors.Selection);
        SampleRail.BorderBrush = Brush(colors.Accent, 55);
        SampleTitle.Fill = SampleItem.Fill = SampleLast.Fill = ink;
        SampleQuestion.Fill = SampleReply.Fill = SampleDetail.Fill = ink;
    }

    private void UpdatePreviewSurface()
    {
        var palette = ViewModel.SelectedPalette;
        var hasImage = WallpaperPreview.Source is not null;
        var visible = !_previewSuspended && (palette is not null || hasImage);
        PreviewFrame.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        PaletteSample.Visibility = palette is null ? Visibility.Collapsed : Visibility.Visible;
        if (!visible)
            return;

        if (palette is null)
        {
            PreviewSurface.Background = new SolidColorBrush(ActualTheme == ElementTheme.Dark ? Colors.Black : Colors.White);
            return;
        }

        var colors = ColorsFor(palette);
        // Fade the decoded image over one solid base. Slider input only changes image opacity.
        PreviewSurface.Background = hasImage ? Brush(colors.Surface) : new LinearGradientBrush
        {
            StartPoint = new(0, 0),
            EndPoint = new(1, 1),
            GradientStops =
            {
                new GradientStop { Color = ColorOf(colors.Glow), Offset = 0 },
                new GradientStop { Color = ColorOf(colors.Surface), Offset = 0.6 },
                new GradientStop { Color = ColorOf(colors.Glow), Offset = 1 }
            }
        };
    }

    private PaletteColors ColorsFor(ThemePalette palette) =>
        ActualTheme == ElementTheme.Dark ? palette.Dark : palette.Light;

    private static SolidColorBrush Brush(uint color, byte opacity = 255) => new(ColorOf(color, opacity));
    private static Color ColorOf(uint color, byte opacity = 255) =>
        Color.FromArgb(opacity, (byte)(color >> 16), (byte)(color >> 8), (byte)color);
}
