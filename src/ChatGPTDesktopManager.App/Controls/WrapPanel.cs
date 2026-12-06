using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ChatGPTDesktopManager.App.Controls;

public sealed class WrapPanel : Panel
{
    private const double Spacing = 8;

    protected override Size MeasureOverride(Size availableSize) => LayoutChildren(availableSize, arrange: false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutChildren(finalSize, arrange: true);
        return finalSize;
    }

    private Size LayoutChildren(Size availableSize, bool arrange)
    {
        double usedWidth = 0;
        double rowWidth = 0;
        double rowHeight = 0;
        double top = 0;

        foreach (var child in Children)
        {
            // Measure collapsed children so they can participate when they become visible.
            if (!arrange)
                child.Measure(availableSize);

            if (child.Visibility == Visibility.Collapsed)
                continue;

            var size = child.DesiredSize;
            var left = rowWidth > 0 ? rowWidth + Spacing : 0;
            if (left > 0 && left + size.Width > availableSize.Width)
            {
                usedWidth = Math.Max(usedWidth, rowWidth);
                top += rowHeight + Spacing;
                rowHeight = 0;
                left = 0;
            }

            if (arrange)
                child.Arrange(new Rect(left, top, size.Width, size.Height));

            rowWidth = left + size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
        }

        return new Size(Math.Max(usedWidth, rowWidth), top + rowHeight);
    }
}
