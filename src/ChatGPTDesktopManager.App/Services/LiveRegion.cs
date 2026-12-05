using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Services;

internal static class LiveRegion
{
    public static void WatchText(TextBlock status)
    {
        var previous = status.Text;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (sender, _) =>
        {
            var element = (TextBlock)sender;
            if (element.Text == previous)
                return;

            previous = element.Text;
            if (element.IsLoaded && element.Visibility == Visibility.Visible && !string.IsNullOrEmpty(previous)
                && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                FrameworkElementAutomationPeer.CreatePeerForElement(element)?
                    .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        });
    }
}
