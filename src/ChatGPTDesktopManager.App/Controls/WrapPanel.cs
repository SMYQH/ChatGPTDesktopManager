using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ChatGPTDesktopManager.App.Controls;

public sealed class WrapPanel : Panel
{
    private readonly List<(UIElement Child, Rect Bounds)> _placements = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        _placements.Clear();
        var layout = new WrapLayout(availableSize.Width);
        foreach (var child in Children)
        {
            // Measure collapsed children so they can participate when they become visible.
            child.Measure(availableSize);
            if (child.Visibility != Visibility.Collapsed)
                _placements.Add((child, layout.Place(child.DesiredSize)));
        }
        return layout.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Rounding an Auto column must never introduce a row that Measure did not reserve.
        foreach (var (child, bounds) in _placements)
            child.Arrange(bounds);
        return finalSize;
    }
}

internal struct WrapLayout(double availableWidth)
{
    private const double Spacing = 8;
    private double _usedWidth;
    private double _rowWidth;
    private double _rowHeight;
    private double _top;

    public readonly Size DesiredSize => new(Math.Max(_usedWidth, _rowWidth), _top + _rowHeight);

    public Rect Place(Size size)
    {
        var left = _rowWidth > 0 ? _rowWidth + Spacing : 0;
        // Compare at the same precision as Windows.Foundation.Size.
        if (left > 0 && (float)(left + size.Width) > availableWidth)
        {
            _usedWidth = Math.Max(_usedWidth, _rowWidth);
            _top += _rowHeight + Spacing;
            _rowHeight = 0;
            left = 0;
        }

        _rowWidth = left + size.Width;
        _rowHeight = Math.Max(_rowHeight, size.Height);
        return new Rect(left, _top, size.Width, size.Height);
    }
}
