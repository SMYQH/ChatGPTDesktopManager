using System.Runtime.InteropServices.WindowsRuntime;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class AppearancePage
{
    internal async Task CheckLibraryLayoutAsync(Window window)
    {
        var original = window.AppWindow.ClientSize;
        var scale = XamlRoot.RasterizationScale;
        foreach (var width in new[] { 560, 370, 680 })
        {
            window.AppWindow.ResizeClient(new((int)Math.Round(width * scale), original.Height));
            await UntilAsync(() => Math.Abs(XamlRoot.Size.Width - width) < 4, "Library layout did not settle.");
            await Task.Delay(160);
            UpdateLayout();
            var actions = new[] { ArchiveButton, WallpaperButton, RefreshLibraryButton, ClearSelectionButton };
            var bounds = actions.Select(button =>
            {
                Require(button.Visibility == Visibility.Visible && button.ActualWidth > 0 && button.ActualHeight > 0 &&
                    !Children(button).OfType<TextBlock>().Any(text => text.IsTextTrimmed),
                    $"Clipped library button {button.Name} at {width}.");
                return button.TransformToVisual(null).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            }).ToArray();
            // Keep the existing packaging smoke test's three primary actions together at 560 DIPs.
            Require((Math.Abs(bounds[0].Top - bounds[2].Top) <= 1) == (width >= 560),
                $"Unexpected library action wrap at {width} DIPs.");
            for (int index = 1; index < bounds.Length; index++)
            {
                var prior = bounds[index - 1];
                var next = bounds[index];
                var sameRow = Math.Abs(next.Top - prior.Top) <= 1;
                Require(next.Right <= XamlRoot.Size.Width + 1 && (sameRow ? next.Left >= prior.Right - 1 :
                    next.Top >= prior.Bottom - 1 && Math.Abs(next.Left - bounds[0].Left) <= 1),
                    $"Library action order or alignment at {width} DIPs, {actions[index].Name}.");
            }
        }
        window.AppWindow.ResizeClient(original);
        await UntilAsync(() => Math.Abs(XamlRoot.Size.Width * scale - original.Width) < 4, "Library size did not recover.");
    }

    internal void CheckSwatches(ElementTheme theme)
    {
        Require(ActualTheme == theme, "Appearance did not follow the requested theme.");
        var swatches = new[] { TidepoolSwatch, IrisSwatch, EmberSwatch };
        foreach (var (swatch, palette) in swatches.Zip(ThemePalette.All))
        {
            var expected = (theme == ElementTheme.Dark ? palette.Dark : palette.Light).Accent;
            Require(swatch.Fill is SolidColorBrush brush && brush.Color == ColorOf(expected),
                $"Stale {palette.Id} swatch after navigation to {theme}.");
        }
    }

    private async Task CheckPortraitAsync()
    {
        UpdateLayout();
        var image = new RenderTargetBitmap();
        await image.RenderAsync(PreviewSurface, (int)PreviewSurface.Width, (int)PreviewSurface.Height);
        using var bytes = (await image.GetPixelsAsync()).AsStream();
        int BlueAt(int row)
        {
            bytes.Position = (row * image.PixelWidth + image.PixelWidth / 2) * 4;
            return bytes.ReadByte();
        }
        // UniformToFill enlarges the middle third of a fitted portrait, hiding both ends.
        var range = BlueAt(image.PixelHeight / 10) - BlueAt(image.PixelHeight * 9 / 10);
        Require(range > 110 * WallpaperPreview.Opacity, $"Portrait preview cropped or covered. Blue range {range}.");
    }

    internal async Task CheckAppearanceActionsAsync(ControlActions input, ShellPage.BlockedRenderer renderer,
        ElementTheme theme, Action<string> observe)
    {
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2d, XamlRoot.RasterizationScale })
        {
            var (width, height) = PreviewPixelBounds(scale);
            Require(width == Math.Ceiling(PreviewSurface.Width * scale) && height == Math.Ceiling(PreviewSurface.Height * scale),
                $"Preview decode bounds {width} × {height} exceeded or undersampled the visible frame at {scale}x.");
        }
        await input.SelectAsync(TidepoolPalette, "PreviewTidepool", () => ViewModel.SelectedPalette == ThemePalette.Tidepool
            && PreviewFrame.Visibility == Visibility.Visible && PaletteSample.Visibility == Visibility.Visible && !HasFixturePreview);
        Require(LibraryStatus.Visibility == Visibility.Collapsed, "Palette suggestion stayed after choosing a palette.");
        SetPreviewSuspended(true);
        Require(PreviewFrame.Visibility == Visibility.Collapsed, "Suspended palette preview stayed visible.");
        SetPreviewSuspended(false);
        Require(PreviewFrame.Visibility == Visibility.Visible && !HasFixturePreview, "Palette preview failed to resume.");
        await Task.Delay(100);
        await SnapshotAsync(this, $"{theme}-Tidepool");
        await input.SelectAsync(IrisPalette, "PreviewIris", () => ViewModel.SelectedPalette == ThemePalette.Iris);
        await input.SelectAsync(EmberPalette, "PreviewEmber", () => ViewModel.SelectedPalette == ThemePalette.Ember);
        await input.SelectAsync(NativePalette, "PreviewOriginal", () => ViewModel.SelectedPalette is null
            && PreviewFrame.Visibility == Visibility.Collapsed && !ViewModel.HasSelection);
        Require(LibraryStatus.Visibility == Visibility.Visible && LibraryStatus.Text == Strings.Get("ThemeEmpty"),
            "No guidance after clearing the palette in an empty library.");

        await input.ClickAsync(ArchiveButton, "ImportArchive", () => !ViewModel.IsBusy && ViewModel.Selected?.Id == "local");
        await input.ClickAsync(WallpaperButton, "ImportWallpaper", () => !ViewModel.IsBusy && HasFixturePreview &&
            ViewModel.CanAdjustTransparency && ViewModel.Themes.Count == 2 && !ViewModel.IsTransparencyLoading);
        await CheckPortraitAsync();
        var previous = ViewModel.Themes;
        await input.ClickAsync(RefreshLibraryButton, "RefreshFiles", () => !ViewModel.IsBusy && HasFixturePreview &&
            !ReferenceEquals(previous, ViewModel.Themes) && !ViewModel.IsTransparencyLoading);
        var preview = WallpaperPreview.Source;
        await input.SetRangeAsync(TransparencySlider, 72, () => ViewModel.Transparency == 72);
        await FlushPendingTransparencyAsync();
        await input.ClickAsync(TransparencyResetButton, "ResetTint", () => ViewModel.FollowsDefault &&
            ViewModel.Transparency == WallpaperTransparency.Default && !TransparencyResetButton.IsEnabled);
        await input.SelectAsync(IrisPalette, "TintedPreview", () => ViewModel.SelectedPalette == ThemePalette.Iris
            && HasFixturePreview && PaletteSample.Visibility == Visibility.Visible);
        Require(ReferenceEquals(preview, WallpaperPreview.Source), "Palette or tint changes decoded the wallpaper again.");
        observe("Tinted");
        await SnapshotAsync(this, $"{theme}-Iris");
        await input.ClickAsync(StartButton, "PendingEnable", () => ViewModel.CanCancel && SessionProgress.IsActive);
        observe("PendingEnable");
        await input.ClickAsync(CancelOperationButton, "CancelEnable", () => !ViewModel.IsBusy
            && ViewModel.SessionStatusKey == "ThemeOperationCancelled" && renderer.ThemeWrites == 0);
        await input.ClickAsync(StartButton, "BlockedEnable", () => ViewModel.CanForceCloseForEnable);
        const string title = "ThemeCloseForEnableTitle";
        await input.AnswerAsync(await input.OpenAsync(CloseForEnableButton, title), title, false,
            () => !_dialogOpen && ViewModel.CanForceCloseForEnable && renderer.ThemeWrites == 0);
        await input.AnswerAsync(await input.OpenAsync(CloseForEnableButton, title), title, true,
            () => ViewModel.SessionStatusKey == "ThemeClosingForEnable" && !ViewModel.CanCancel);
        renderer.CompleteClose(ChatGptCloseResult.Exited);
        await UntilAsync(() => !ViewModel.IsBusy && renderer.Applied?.Palette == ThemePalette.Iris &&
            renderer.Applied.Manifest.Id == ViewModel.Selected?.Id && PauseButton.IsEnabled, "Combined theme was not applied.");
        await input.ClickAsync(PauseButton, "Pause", () => !ViewModel.IsBusy && ResumeButton.IsEnabled && renderer.Applied is null);
        await input.SelectAsync(EmberPalette, "PreviewWhilePaused", () => ViewModel.HasDraft && DraftHint.Visibility == Visibility.Visible
            && DraftHint.Text == Strings.Get("PaletteDraftPaused"));
        await input.ClickAsync(ResumeButton, "ResumePrevious", () => !ViewModel.IsBusy && renderer.Applied?.Palette == ThemePalette.Iris
            && SessionStatus.Visibility == Visibility.Collapsed && DraftHint.Text == Strings.Get("PaletteDraft.Text"));
        await SnapshotAsync(this, $"{theme}-Draft");
        await input.ClickAsync(ApplyButton, "ApplyPalette", () => !ViewModel.IsBusy && !ViewModel.HasDraft
            && renderer.Applied?.Palette == ThemePalette.Ember);
        await input.ClickAsync(ClearSelectionButton, "DeselectFile", () => ViewModel.Selected is null &&
            !HasFixturePreview && PaletteSample.Visibility == Visibility.Visible && ViewModel.Themes.Count == 2);
        await input.ClickAsync(ApplyButton, "PaletteOnly", () => !ViewModel.IsBusy && !ViewModel.HasDraft
            && renderer.Applied?.Palette == ThemePalette.Ember && renderer.Applied.WallpaperBytes.IsEmpty);
        await Task.Delay(100);
        await SnapshotAsync(this, $"{theme}-Ember");
        await input.SelectAsync(NativePalette, "PreviewRestore", () => DraftHint.Text == Strings.Get("PaletteRestoreHint")
            && !ApplyButton.IsEnabled && SessionStatus.Visibility == Visibility.Collapsed && renderer.Applied?.Palette == ThemePalette.Ember);
        await input.SelectAsync(EmberPalette, "ReselectApplied", () => !ViewModel.HasDraft && ApplyButton.IsEnabled
            && DraftHint.Visibility == Visibility.Collapsed && SessionStatus.Text == Strings.Get("ThemeApplied"));
        await _community!.CheckImportAsync(input, observe, () => !_dialogOpen);
        Require(ViewModel.Selected?.Id == "example" && renderer.Applied?.Palette == ThemePalette.Ember &&
            renderer.Applied.Manifest.Id != "example", "Community import changed the renderer.");
        var index = ViewModel.Themes.ToList().FindIndex(item => item.Id == "local");
        await UntilAsync(() => ThemeList.ContainerFromIndex(index) is ListViewItem, "Local file not realized.");
        await input.SelectAsync((ListViewItem)ThemeList.ContainerFromIndex(index), "SelectLocal",
            () => ViewModel.Selected?.Id == "local" && ViewModel.HasDraft, "ThemeList");
    }
}

public sealed partial class CommunityThemesPage
{
    internal async Task CheckImportAsync(ControlActions input, Action<string> observe, Func<bool> dialogCompleted)
    {
        await input.ClickAsync(LoadButton, "Loading", () => ViewModel.IsBusy && CancelButton.Visibility == Visibility.Visible);
        observe("CommunityBusy");
        await input.ClickAsync(CancelButton, "CancelCatalog", () => !ViewModel.IsBusy && ViewModel.StatusKey == "CommunityCanceled");
        await input.ClickAsync(LoadButton, "CatalogLoaded", () => !ViewModel.IsBusy &&
            CommunityList.ContainerFromIndex(0) is ListViewItem);
        await input.SelectAsync((ListViewItem)CommunityList.ContainerFromIndex(0), "SelectCatalogEntry",
            () => ImportButton.IsEnabled && ViewModel.Selected?.Id == "example", "CommunityList");
        const string title = "CommunityConfirmTitle";
        await input.AnswerAsync(await input.OpenAsync(ImportButton, title), title, false,
            () => dialogCompleted() && !ViewModel.IsBusy && ViewModel.StatusKey == "CommunityChoose");
        await input.AnswerAsync(await input.OpenAsync(ImportButton, title), title, true,
            () => !ViewModel.IsBusy && ViewModel.StatusKey == "CommunityImported");
        observe("CommunityImported");
    }
}
