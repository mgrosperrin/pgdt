using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;

namespace PGDT.VisualStudio.Windows;

/// <summary>Makes a screen reader say a text that changes. AutomationProperties.LiveSetting alone does not.</summary>
internal static class LiveRegions
{
    /// <summary>Follows some texts of a window.</summary>
    /// <param name="model">What the window shows.</param>
    /// <param name="elements">Text blocks and text boxes with a LiveSetting.</param>
    public static void Follow(INotifyPropertyChanged model, params FrameworkElement[] elements)
    {
        var texts = elements.Select(TextOf).ToArray();
        model.PropertyChanged += (_, _) => SayAsync().FileAndForget("pgdt/live");

        async Task SayAsync()
        {
            // After the bindings.
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(alwaysYield: true);
            for (var index = 0; index < elements.Length; index++)
            {
                var text = TextOf(elements[index]);
                if (text == texts[index])
                {
                    continue;
                }

                texts[index] = text;
                if (text != "" && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                {
                    UIElementAutomationPeer.CreatePeerForElement(elements[index])?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }
            }
        }
    }

    private static string TextOf(FrameworkElement element) => element is TextBox box ? box.Text : ((TextBlock)element).Text;
}
