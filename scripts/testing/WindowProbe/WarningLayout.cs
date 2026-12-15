using System;
using System.IO;
using System.Windows;

namespace WindowProbe;

// The background probe and disposable CI acceptance both receive UI Automation rectangles in pixels.
public sealed record WarningLayout(double BottomDip, double RightDip, double GapDip, bool Wrapped)
{
    public static WarningLayout Measure(double scale, Rect box, Rect first, Rect last)
    {
        if (!(scale > 0 && first.Width > 0 && first.Height > 0 && last.Width > 0 && last.Height > 0))
            throw new InvalidDataException("Warning action dimensions or DPI are unavailable.");
        var bottom = (box.Bottom - Math.Max(first.Bottom, last.Bottom)) / scale;
        var right = (box.Right - Math.Max(first.Right, last.Right)) / scale;
        var gap = Math.Max(last.Left - first.Right, last.Top - first.Bottom) / scale;
        if (!box.Contains(first) || !box.Contains(last) || first.IntersectsWith(last)
            || gap < 7 || bottom < 15 || right < 15)
            throw new InvalidDataException("Warning actions overlap, clip or lack the required padding.");
        return new(bottom, right, gap, last.Top >= first.Bottom);
    }
}
