using Windows.UI.ViewManagement;
using NativeElement = Microsoft.UI.Xaml.FrameworkElement;

namespace ProdKeeper;

internal static class FieldFeedback
{
    internal static void Attach(IElementHandler handler, IElement element)
    {
        if (element is not View view || view is not (Entry or Editor or Picker or DatePicker or TimePicker or Switch or CheckBox or Button)
            || handler.PlatformView is not NativeElement field || new AccessibilitySettings().HighContrast)
            return;

        var focus = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 135, 135, 139));
        field.FocusVisualPrimaryBrush = focus;
        if (view is Button && field is Microsoft.UI.Xaml.Controls.Button button)
        {
            if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue("WorkspaceButtonTemplate", out var template)
                && template is Microsoft.UI.Xaml.Controls.ControlTemplate buttonTemplate)
                button.Template = buttonTemplate;
        }
    }
}
