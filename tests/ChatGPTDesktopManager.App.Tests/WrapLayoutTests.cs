using ChatGPTDesktopManager.App.Controls;
using Windows.Foundation;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class WrapLayoutTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    public void Warning_actions_keep_spacing_at_fractional_scale_and_with_wrapped_labels(double scale)
    {
        // Exercise measured-size inputs for short and long labels. Real font metrics require WinUI.
        foreach (var (restore, exit) in new[] { (105, 182), (159, 242) })
        foreach (var zoom in new[] { 1.0, 1.5, 2.0 })
        foreach (var available in new[] { 216, 320, 1040 })
        {
            Size Button(double width) => new(Math.Min(available, Math.Ceiling(width * zoom * scale) / scale),
                12 + Math.Ceiling(width * zoom / available) * 20 * zoom);
            var layout = new WrapLayout(available);
            var first = layout.Place(Button(restore));
            var second = layout.Place(Button(exit));
            Assert.InRange(second.Right, 1, available);
            if (first.Width + 8 + second.Width > available)
                Assert.Equal(first.Bottom + 8, second.Top);
            else
                Assert.Equal(0, second.Top);
            Assert.Equal(Math.Max(first.Bottom, second.Bottom), layout.DesiredSize.Height);
        }
    }

    [Theory]
    [InlineData(64, 136, 1.25)]
    [InlineData(117, 195, 1.5)]
    [InlineData(158, 242, 1.75)]
    [InlineData(180, 270, 2)]
    public void Maintenance_buttons_fit_the_width_returned_to_the_auto_column(int first, int second, double scale)
    {
        var reinstall = new Size(first / scale, 32);
        var uninstall = new Size(second / scale, 32);
        var measured = new WrapLayout(double.PositiveInfinity);
        measured.Place(reinstall);
        measured.Place(uninstall);

        var exact = new WrapLayout(measured.DesiredSize.Width);
        exact.Place(reinstall);
        var button = exact.Place(uninstall);
        Assert.Equal(0, button.Y);
        Assert.Equal(32, exact.DesiredSize.Height);

        var narrower = new WrapLayout(measured.DesiredSize.Width - 1 / scale);
        narrower.Place(reinstall);
        button = narrower.Place(uninstall);
        Assert.Equal(0, button.X);
        Assert.Equal(40, button.Y);
        Assert.Equal(72, narrower.DesiredSize.Height);
    }

    [Fact]
    public void Wrapped_rows_reserve_their_tallest_child_and_keep_the_widest_row()
    {
        var layout = new WrapLayout(240);
        Assert.Equal(new Size(0, 0), layout.DesiredSize);
        layout.Place(new Size(100, 44));
        layout.Place(new Size(112, 32));
        Assert.Equal(new Rect(0, 52, 120, 32), layout.Place(new Size(120, 32)));
        Assert.Equal(new Size(220, 84), layout.DesiredSize);
    }
}
