using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using NativeAutomation = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Microsoft.UI.Xaml.Automation.Peers;

namespace ProdKeeper;

internal sealed class WindowsLayoutHandler : LayoutHandler
{
    protected override LayoutPanel CreatePlatformView() =>
        new WorkspacePanel { CrossPlatformLayout = VirtualView };
}

internal sealed partial class WorkspacePanel : LayoutPanel
{
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        // Like a native Grid, let UI Automation walk directly to the children
        // of structural layouts. Keep MAUI's peer for interactive or named groups.
        if (CrossPlatformLayout is not View view || view.GestureRecognizers.Count != 0 ||
            IsTabStop || !string.IsNullOrEmpty(view.AutomationId) ||
            !string.IsNullOrEmpty(SemanticProperties.GetDescription(view)) ||
            !string.IsNullOrEmpty(SemanticProperties.GetHint(view)) ||
            SemanticProperties.GetHeadingLevel(view) != SemanticHeadingLevel.None ||
            ReadLocalValue(NativeAutomation.AccessibilityViewProperty) is AccessibilityView ||
            !string.IsNullOrEmpty(NativeAutomation.GetAutomationId(this)) ||
            !string.IsNullOrEmpty(NativeAutomation.GetName(this)) ||
            !string.IsNullOrEmpty(NativeAutomation.GetHelpText(this)))
            return base.OnCreateAutomationPeer();

        return null!;
    }
}

