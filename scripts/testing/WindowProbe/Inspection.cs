using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Rect = System.Windows.Rect;

namespace WindowProbe;

internal sealed record Finding(string Name, string Outcome, string Reason = "", object? Data = null);

internal static class Inspection
{
    private static readonly Condition Controls = new OrCondition(
        new[] { ControlType.Button, ControlType.CheckBox, ControlType.ComboBox, ControlType.Slider,
            ControlType.MenuItem, ControlType.TabItem, ControlType.Hyperlink, ControlType.ScrollBar,
            ControlType.Edit, ControlType.List, ControlType.Window, ControlType.ToolTip }
            .Select(role => new PropertyCondition(AutomationElement.ControlTypeProperty, role)).ToArray());

    private static AutomationElement Root(BoundWindow window)
    {
        window.EnsureRenderable();
        var root = AutomationElement.FromHandle(window.Hwnd);
        Guard.Require(root.Current.ProcessId == window.Identity.Pid, "UI Automation returned a different process.");
        return root;
    }

    private static AutomationElement? Find(AutomationElement root, string id) => root.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    // Rect.IntersectsWith also accepts zero-sized rectangles and edges that merely touch.
    internal static bool HasVisibleArea(Rect rect, Rect bounds, bool offscreen) =>
        !offscreen && Math.Min(rect.Right, bounds.Right) > Math.Max(rect.Left, bounds.Left)
        && Math.Min(rect.Bottom, bounds.Bottom) > Math.Max(rect.Top, bounds.Top);

    // A named manager control can have a role outside the common set. ChatGPT queries stay role-only.
    internal static Condition InventoryFilter(string[]? known) => known is { Length: > 0 }
        ? new OrCondition([Controls, .. known.Select(id => new PropertyCondition(AutomationElement.AutomationIdProperty, id))])
        : Controls;

    internal static object Inventory(BoundWindow window, string[]? known)
    {
        var root = Root(window);
        var items = root.FindAll(TreeScope.Descendants, InventoryFilter(known));
        Guard.Require(items.Count > 0 && items.Count <= 4096, "Background accessibility tree unavailable or too large.");
        var counts = new Dictionary<string, int>();
        var details = new List<object>();
        var dpi = Native.GetDpiForWindow(window.Hwnd);
        var bounds = root.Current.BoundingRectangle;
        Guard.Require(dpi != 0 && !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0, "Window bounds unavailable.");
        foreach (AutomationElement item in items)
        {
            var role = item.Current.ControlType.ProgrammaticName;
            counts[role] = counts.GetValueOrDefault(role) + 1;
            // Never request ChatGPT text, values, automation IDs, document contents or accessible names.
            if (known is null)
                continue;
            var id = item.Current.AutomationId;
            if (!known.Contains(id, StringComparer.Ordinal))
                continue;
            var rect = item.Current.BoundingRectangle;
            var visible = HasVisibleArea(rect, bounds, item.Current.IsOffscreen);
            details.Add(new
            {
                Id = id,
                Role = role,
                Visible = visible,
                Enabled = item.Current.IsEnabled,
                Focusable = item.Current.IsKeyboardFocusable,
                CanInvoke = item.TryGetCurrentPattern(InvokePattern.Pattern, out _),
                CanSelect = item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _),
                Width = visible ? Math.Round(rect.Width * 96 / dpi) : 0,
                Height = visible ? Math.Round(rect.Height * 96 / dpi) : 0
            });
        }
        window.EnsureRenderable();
        Guard.Require(known is null || details.Count != 0, "No known manager controls were exposed by UI Automation.");
        return new { Dpi = dpi, Width = bounds.Width, Height = bounds.Height, Roles = counts, Controls = details };
    }

    internal static object Warning(BoundWindow manager)
    {
        var root = Root(manager);
        var bar = Find(root, "ThemeDebuggerWarning") ?? throw new Unavailable("The debugger warning is not present.");
        var restore = Find(bar, "RestoreThemeButton");
        var exit = Find(bar, "ForceExitButton");
        if (restore is null || exit is null || bar.Current.IsOffscreen)
            throw new Unavailable("The warning or its actions are not exposed on this desktop.");
        var scale = Native.GetDpiForWindow(manager.Hwnd) / 96d;
        var viewport = Find(root, "WarningViewport") ?? throw new Unavailable("The warning viewport is not exposed.");
        return MeasureWarning(scale, bar.Current.BoundingRectangle, restore.Current.BoundingRectangle,
            exit.Current.BoundingRectangle, viewport.Current.BoundingRectangle,
            viewport.Current.IsOffscreen || restore.Current.IsOffscreen || exit.Current.IsOffscreen);
    }

    internal static object MeasureWarning(double scale, Rect box, Rect first, Rect last, Rect viewport, bool offscreen)
    {
        Guard.Require(scale > 0 && !box.IsEmpty && first.Width > 0 && first.Height > 0 && last.Width > 0 && last.Height > 0,
            "Warning layout is not available from UI Automation.");
        var result = WarningLayout.Measure(scale, box, first, last);
        Guard.Require(!offscreen && viewport.Contains(first) && viewport.Contains(last),
            "Both warning actions must be visible in the warning viewport. No automatic scrolling was attempted.");
        return result;
    }

    internal static object Scroll(BoundWindow window, bool manager)
    {
        var root = Root(window);
        AutomationElement? surface;
        if (manager)
            surface = Find(root, "BodyScroll");
        else
        {
            var documents = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true)));
            surface = documents.Count == 1 ? documents[0] : null;
        }
        if (surface is null || !surface.Current.IsEnabled ||
            !HasVisibleArea(surface.Current.BoundingRectangle, root.Current.BoundingRectangle, surface.Current.IsOffscreen) ||
            !surface.TryGetCurrentPattern(ScrollPattern.Pattern, out var current) ||
            current is not ScrollPattern scroll || !scroll.Current.VerticallyScrollable)
            throw new Unavailable("A single visible vertical UIA scroll target is required. No input fallback.");
        var initial = scroll.Current.VerticalScrollPercent;
        Guard.Require(initial is >= 0 and <= 100, "Cannot preserve the original scroll position.");
        var target = initial < 50 ? 100.0 : 0.0;
        var before = Frame.Capture(window);
        Frame moved;
        double elapsed;
        window.EnsureRenderable();
        try
        {
            var sw = Stopwatch.StartNew();
            scroll.SetScrollPercent(ScrollPattern.NoScroll, target);
            WaitForPosition(scroll, target);
            elapsed = sw.Elapsed.TotalMilliseconds;
            Thread.Sleep(250);
            moved = Frame.Capture(window);
        }
        finally
        {
            try
            {
                window.EnsureRenderable();
                scroll.SetScrollPercent(ScrollPattern.NoScroll, initial);
                WaitForPosition(scroll, initial);
            }
            catch (Exception error) when (IsProviderError(error))
            {
                throw new InvalidDataException("Could not confirm scroll restoration. Inspect the dedicated window.");
            }
        }
        Thread.Sleep(250);
        var restored = Frame.Capture(window);
        Frame.VerifyChange(before, moved, restored);
        return new { UiAutomationScrollMs = elapsed, ImageChangeFraction = before.Difference(moved),
            RestoredDrift = before.Difference(restored), before.Width, before.Height };
    }

    private static void WaitForPosition(ScrollPattern target, double percent)
    {
        var sw = Stopwatch.StartNew();
        while (!AtPosition(target.Current.VerticalScrollPercent, percent))
        {
            Guard.Require(sw.Elapsed < TimeSpan.FromSeconds(2), "Background scrolling did not settle.");
            Thread.Sleep(80);
        }
    }

    internal static bool AtPosition(double observed, double target)
    {
        Guard.Require(observed is >= 0 and <= 100, "Background scroll position unavailable.");
        return Math.Abs(observed - target) <= 1;
    }

    internal static bool IsProviderError(Exception e) =>
        e is Unavailable or COMException or InvalidOperationException or ElementNotAvailableException
            or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or System.ComponentModel.Win32Exception
            or NotSupportedException or ExternalException or IOException;

    internal static Finding Observe(string name, Func<object> read)
    {
        try { return new(name, "Passed", Data: read()); }
        catch (InvalidDataException error) { return new(name, "Failed", error.Message); }
        catch (Unavailable error) { return new(name, "Skipped", error.Message); }
        catch (Exception error) when (IsProviderError(error))
        {
            return new(name, "Skipped", $"Background provider unavailable ({error.GetType().Name}).");
        }
    }
}
