using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using ChatGPTDesktopManager.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

internal sealed record ControlAction(int Sequence, string Theme, string Id, string Outcome, string Pattern,
    bool HitTest, int? Clicks, int? LumaRange,
    double X, double Y, double Width, double Height, double ElapsedMs);

/// <summary>Runs only in the private XAML tree. Providers invoke the real handlers without global input.</summary>
internal sealed class ControlActions(FrameworkElement surface, ElementTheme theme, List<ControlAction> actions,
    Action<string> trace)
{
    private IEnumerable<UIElement> Popups() => VisualTreeHelper.GetOpenPopupsForXamlRoot(surface.XamlRoot)
        .Where(p => p.IsOpen && p.Child is not null).Select(p => p.Child);

    private ContentDialog? CurrentDialog() => Popups()
        .SelectMany(p => Children(p).Prepend(p)).OfType<ContentDialog>().SingleOrDefault();

    internal static string Id(FrameworkElement element)
    {
        var id = AutomationProperties.GetAutomationId(element);
        return string.IsNullOrEmpty(id) ? element.Name : id;
    }

    internal static bool Hits(FrameworkElement control, Point point, UIElement root)
    {
        var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, root).FirstOrDefault();
        for (DependencyObject? current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current == control)
                return true;
        return false;
    }

    private (Point Center, UIElement Root) Locate(FrameworkElement element)
    {
        var root = Popups().FirstOrDefault(p => p == element || Children(p).Contains(element)) ?? surface;
        var center = element.TransformToVisual(null).TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        return (center, root);
    }

    private bool Reachable(FrameworkElement target)
    {
        if (!target.IsLoaded || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            return false;
        for (DependencyObject? current = target; current is UIElement item; current = VisualTreeHelper.GetParent(current))
            if (!item.IsHitTestVisible || item.Opacity <= 0 || item.Visibility != Visibility.Visible)
                return false;
        var (center, root) = Locate(target);
        if (center.X < 0 || center.Y < 0 || center.X >= surface.ActualWidth || center.Y >= surface.ActualHeight)
            return false;
        if (root == surface && (CurrentDialog() is not null || Popups().Any(p =>
            VisualTreeHelper.FindElementsInHostCoordinates(center, p).Any())))
            return false;
        return Hits(target, center, root);
    }

    // Sample the enclosing XAML surface. Rendering a button in isolation would hide any
    // overlapping sibling with IsHitTestVisible=false. This detects a covered label, not WCAG contrast.
    private async Task<int> MeasurePaintAsync(FrameworkElement target)
    {
        var root = (FrameworkElement?)CurrentDialog() ?? surface;
        var origin = target.TransformToVisual(root).TransformPoint(new Point());
        var render = new RenderTargetBitmap();
        await render.RenderAsync(root, (int)root.ActualWidth, (int)root.ActualHeight);
        var scaleX = render.PixelWidth / root.ActualWidth;
        var scaleY = render.PixelHeight / root.ActualHeight;
        var left = (int)Math.Ceiling((origin.X + 4) * scaleX);
        var right = (int)Math.Floor((origin.X + target.ActualWidth - 4) * scaleX);
        var top = (int)Math.Ceiling((origin.Y + 4) * scaleY);
        var bottom = (int)Math.Floor((origin.Y + target.ActualHeight - 4) * scaleY);
        Require(left >= 0 && right <= render.PixelWidth && top >= 0 && bottom <= render.PixelHeight &&
            left < right && top < bottom, $"Clipped paint for {Id(target)}.");
        var bytes = await render.GetPixelsAsync();
        using var stream = bytes.AsStream();
        var row = new byte[checked((right - left) * 4)];
        var minimum = 255;
        var maximum = 0;
        for (var y = top; y < bottom; y++)
        {
            stream.Position = checked((y * render.PixelWidth + left) * 4);
            stream.ReadExactly(row);
            for (var offset = 0; offset < row.Length; offset += 4)
            {
                var value = (19 * row[offset] + 183 * row[offset + 1] + 54 * row[offset + 2]) / 256;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }
        }
        return maximum - minimum;
    }

    private async Task UseAsync(Control control, string id, string outcome, string pattern,
        Action<AutomationPeer> use, Func<bool> completed, Func<int>? clicks = null)
    {
        var action = $"{theme} {id} {outcome}";
        trace(action);
        await UntilAsync(() => control.IsLoaded && control.IsEnabled && control.Visibility == Visibility.Visible &&
            control.ActualWidth > 0 && control.ActualHeight > 0, $"Unavailable action {action}.");
        // A previous action may have inserted a preview or changed a stacked row's height.
        // Settle the layout before the scroll viewer computes the requested target offset.
        surface.UpdateLayout();
        control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
        await Task.Delay(40);
        try { await UntilAsync(() => Reachable(control), $"Covered or clipped target {action}."); }
        catch (InvalidDataException error)
        {
            var (point, root) = Locate(control);
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, root).FirstOrDefault();
            throw new InvalidDataException($"{error.Message} Center {point.X:F1},{point.Y:F1} on " +
                $"{surface.ActualWidth:F1} x {surface.ActualHeight:F1}. Top {hit?.GetType().Name ?? "none"}.");
        }
        var actualTheme = control.ActualTheme;
        Require(actualTheme == theme && (CurrentDialog() is not { } dialog || dialog.ActualTheme == theme),
            $"Wrong rendered mode for {action}. Control rendered {actualTheme}.");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(control);
        var clearGlyph = id == "CacheDirectoryInput.DeleteButton";
        if (peer is null || string.IsNullOrWhiteSpace(peer.GetName()) && control is not ScrollViewer && !clearGlyph)
            throw new InvalidDataException($"Missing accessible name {action}.");
        // The TextBox template exposes its clear glyph as a raw helper, with keyboard access on its owner.
        if (control is ButtonBase and not RadioButton && !clearGlyph)
            Require(control.IsTabStop, $"Missing keyboard access {action}.");
        if (control is not ScrollViewer)
            Require(!Children(control).OfType<TextBlock>().Any(t => t.IsTextTrimmed), $"Truncated control {action}.");
        int? luma = null;
        if (control is Button or HyperlinkButton or RadioButton)
        {
            luma = await MeasurePaintAsync(control);
            Require(luma >= 40 && Reachable(control), $"Covered or unreadable label {action}, range {luma}.");
        }
        var (center, _) = Locate(control);
        var width = control.ActualWidth;
        var height = control.ActualHeight;
        var elapsed = Stopwatch.StartNew();
        use(peer);
        await UntilAsync(completed, $"Missing result {action}.");
        actions.Add(new(actions.Count + 1, actualTheme.ToString(), id, outcome, pattern, true, clicks?.Invoke(), luma,
            Math.Round(center.X, 1), Math.Round(center.Y, 1),
            Math.Round(width, 1), Math.Round(height, 1), Math.Round(elapsed.Elapsed.TotalMilliseconds, 1)));
    }

    internal async Task ClickAsync(ButtonBase button, string outcome, Func<bool> completed, string? id = null)
    {
        var clicks = 0;
        void Count(object sender, RoutedEventArgs args) => clicks++;
        button.Click += Count;
        try
        {
            await UseAsync(button, id ?? Id(button), outcome, "Invoke", peer =>
            {
                if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                    throw new InvalidDataException($"Missing invoke provider {outcome}.");
                invoke.Invoke();
            }, () => clicks != 0 && completed(), () => clicks);
            Require(clicks == 1, $"Repeated activation {outcome}.");
        }
        finally { button.Click -= Count; }
    }

    internal Task SelectAsync(Control item, string outcome, Func<bool> completed, string? id = null) =>
        UseAsync(item, id ?? Id(item), outcome, "SelectionItem", peer =>
        {
            var select = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
            if (select is null && item is ListViewItem && ItemsControl.ItemsControlFromItemContainer(item) is ListView list)
            {
                // Virtualizing lists expose the data item's provider on the parent peer.
                var owner = FrameworkElementAutomationPeer.CreatePeerForElement(list);
                var items = owner.GetChildren().Where(child => child.GetAutomationControlType() == AutomationControlType.ListItem);
                var data = items.ElementAtOrDefault(list.IndexFromContainer(item));
                select = data?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
            }
            if (select is null)
                throw new InvalidDataException($"Missing selection provider {outcome}.");
            select.Select();
        }, completed);

    internal Task ToggleAsync(Control item, string outcome, Func<bool> completed) =>
        UseAsync(item, Id(item), outcome, "Toggle", peer =>
        {
            if (peer.GetPattern(PatternInterface.Toggle) is not IToggleProvider toggle)
                throw new InvalidDataException($"Missing toggle provider {outcome}.");
            toggle.Toggle();
        }, completed);

    internal async Task ChooseAsync(ComboBox box, int index, string outcome, Func<bool> completed)
    {
        await UseAsync(box, Id(box), "Open-" + outcome, "ExpandCollapse", peer =>
        {
            if (peer.GetPattern(PatternInterface.ExpandCollapse) is not IExpandCollapseProvider expand)
                throw new InvalidDataException($"Missing list provider {outcome}.");
            expand.Expand();
        }, () => box.IsDropDownOpen && box.ContainerFromIndex(index) is ComboBoxItem { IsLoaded: true });
        var target = (ComboBoxItem)box.ContainerFromIndex(index);
        // The popup's selection provider returns UIA_E_ELEMENTNOTENABLED in a non-input desktop.
        // Exercise the realized item's selection and its real change handler without synthesizing global keys.
        await UseAsync(target, Id(box), outcome, "XamlSelection", _ => target.IsSelected = true,
            () => box.SelectedIndex == index);
        // Saving a language temporarily disables the selector. Wait for that write before closing the popup.
        await UntilAsync(() => box.IsEnabled && completed(), $"List state failed {outcome}.");
        if (box.IsDropDownOpen)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(box);
            ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
        }
        await UntilAsync(() => !box.IsDropDownOpen && completed(), $"List selection failed {outcome}.");
    }

    internal Task SetTextAsync(TextBox box, string value, Func<bool> completed) =>
        UseAsync(box, Id(box), "Edit", "XamlText", _ =>
        {
            Require(!box.IsReadOnly, "The draft text box is read-only.");
            box.Text = value;
        }, completed);

    internal Task SetRangeAsync(Slider slider, int value, Func<bool> completed) =>
        UseAsync(slider, Id(slider), "SetTransparency", "RangeValue", peer =>
        {
            if (peer.GetPattern(PatternInterface.RangeValue) is not IRangeValueProvider range || range.IsReadOnly)
                throw new InvalidDataException("Missing transparency slider provider.");
            range.SetValue(value);
        }, completed);

    internal Task ScrollAsync(ScrollViewer viewer, int percent) =>
        UseAsync(viewer, Id(viewer), percent == 0 ? "Top" : "Bottom", "Scroll", peer =>
        {
            if (peer.GetPattern(PatternInterface.Scroll) is not IScrollProvider scroll || !scroll.VerticallyScrollable)
                throw new InvalidDataException("Missing vertical scroll provider.");
            scroll.SetScrollPercent(-1, percent);
        }, () => viewer.ScrollableHeight > 0 && Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight * percent / 100) < 1);

    internal async Task CheckObstructionsAsync(Grid host, FrameworkElement control)
    {
        await UntilAsync(() => Reachable(control), "Missing initial target for obstruction check.");
        foreach (var color in new[] { Microsoft.UI.Colors.Transparent, Microsoft.UI.Colors.White, Microsoft.UI.Colors.Black })
        {
            var mask = new Border { Background = new SolidColorBrush(color) };
            host.Children.Add(mask);
            host.UpdateLayout();
            Require(!Reachable(control), "A transparent or opaque overlay did not block the hit test.");
            if (color.A == 255)
            {
                mask.IsHitTestVisible = false;
                Require(Reachable(control) && await MeasurePaintAsync(control) < 40,
                    "The paint check missed a pointer-transparent opaque overlay.");
            }
            host.Children.Remove(mask);
            host.UpdateLayout();
            Require(Reachable(control) && await MeasurePaintAsync(control) >= 40,
                "Control did not recover after the mask was removed.");
        }
    }

    internal async Task<ContentDialog> OpenAsync(ButtonBase button, string title)
    {
        await ClickAsync(button, "Open-" + title, () => CurrentDialog() is not null);
        return await DialogAsync(title);
    }

    internal async Task<ContentDialog> DialogAsync(string title)
    {
        await UntilAsync(() => CurrentDialog()?.Title?.ToString() == Strings.Get(title), $"Unexpected dialog {title}.");
        var dialog = CurrentDialog()!;
        Require(dialog.DefaultButton == ContentDialogButton.Close, $"Unsafe default for {title}.");
        await UntilAsync(() => Children(dialog).OfType<Button>().Count(button =>
            button.Name is "PrimaryButton" or "CloseButton" && button.IsLoaded && button.ActualWidth > 0) == 2,
            $"Missing dialog buttons {title}.");
        return dialog;
    }

    internal async Task AnswerAsync(ContentDialog dialog, string title, bool accept, Func<bool> completed,
        bool nextDialog = false)
    {
        var name = accept ? "PrimaryButton" : "CloseButton";
        var button = Children(dialog).OfType<Button>().Single(b => b.Name == name);
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        await ClickAsync(button, accept ? "Confirm" : "Dismiss",
            () => closed && (nextDialog ? CurrentDialog() != dialog : CurrentDialog() is null) && completed(), title + "." + name);
        if (!nextDialog)
            await UntilAsync(() => !Popups().Any(p => Children(p).OfType<ContentDialog>().Any()),
                $"Residual modal after {title}.");
    }

    internal void CheckNoDialog() => Require(CurrentDialog() is null, "A modal is still open.");
}
