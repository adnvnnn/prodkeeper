using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media;
using Xaml = Microsoft.UI.Xaml;
using NativeElement = Microsoft.UI.Xaml.FrameworkElement;

namespace ProdKeeper;

internal static class FieldFeedback
{
    private static readonly AccessibilitySettings Accessibility = new();

    internal static void MapPickerTitle(Microsoft.Maui.Handlers.IPickerHandler handler, IPicker picker)
    {
        // MAUI puts Title in a separate header row. Keep the full height for the input.
        var combo = handler.PlatformView;
        combo.PlaceholderText = picker.Title ?? string.Empty;
        Xaml.Automation.AutomationProperties.SetName(combo, picker.Title ?? string.Empty);
    }

    // Keep the MAUI hint intact, including hints changed while the field has focus.
    private static void UpdateHint(object sender, Xaml.RoutedEventArgs args)
    {
        if (sender is not Xaml.Controls.Control input || VisualTreeHelper.GetChildrenCount(input) == 0
            || VisualTreeHelper.GetChild(input, 0) is not NativeElement root)
            return;

        var hint = root.FindName("PlaceholderTextContentPresenter") ?? root.FindName("PlaceholderTextBlock");
        if (hint is Xaml.UIElement label)
            label.Opacity = input.FocusState == Xaml.FocusState.Unfocused ? 1 : 0;
    }

    private static void KeepUniformOutline(object sender, Xaml.RoutedEventArgs args)
    {
        if (sender is not Xaml.Controls.Control input || VisualTreeHelper.GetChildrenCount(input) == 0
            || VisualTreeHelper.GetChild(input, 0) is not NativeElement root)
            return;

        // Preserve the control's outline while WinUI animates the other state properties.
        foreach (var group in Xaml.VisualStateManager.GetVisualStateGroups(root))
        foreach (var state in group.States)
        {
            if (state.Name is not ("Focused" or "PointerOver") || state.Storyboard is not { } storyboard)
                continue;

            for (var i = storyboard.Children.Count - 1; i >= 0; i--)
            {
                var animation = storyboard.Children[i];
                if (Storyboard.GetTargetName(animation) is ("BorderElement" or "Background") &&
                    Storyboard.GetTargetProperty(animation) is "BorderThickness" or "BorderBrush")
                    storyboard.Children.RemoveAt(i);
            }
        }
    }

    internal static void Attach(IElementHandler handler, IElement element)
    {
        if (element is not View view || view is not (Entry or Editor or Picker or DatePicker or TimePicker or Switch or CheckBox or Button)
            || handler.PlatformView is not NativeElement field)
            return;

        if (field is Xaml.Controls.ComboBox combo && view is Picker)
        {
            combo.Loaded += static (sender, _) =>
            {
                var picker = (Xaml.Controls.ComboBox)sender;
                picker.Header = null;
                picker.HeaderTemplate = null;
            };
        }
        if (view is Entry or Editor or Picker)
        {
            field.Loaded += UpdateHint;
            field.GotFocus += UpdateHint;
            field.LostFocus += UpdateHint;
        }
        if (Accessibility.HighContrast)
            return;

        var focus = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 135, 135, 139));
        field.FocusVisualPrimaryBrush = focus;
        if (view is (Entry or Editor or Picker or DatePicker or TimePicker)
            && field is Microsoft.UI.Xaml.Controls.Control input)
        {
            input.CornerRadius = new Microsoft.UI.Xaml.CornerRadius(8);
            input.BorderThickness = new Microsoft.UI.Xaml.Thickness(1);
            input.UseSystemFocusVisuals = false;
            input.Loaded += KeepUniformOutline;
            var hovered = false;
            void UpdateBorder()
            {
                var dark = input.ActualTheme == Microsoft.UI.Xaml.ElementTheme.Dark;
                var active = input.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused;
                byte shade = (active, hovered) switch
                {
                    (true, _) => dark ? (byte)145 : (byte)133,
                    (_, true) => dark ? (byte)112 : (byte)171,
                    _ => dark ? (byte)90 : (byte)193
                };
                input.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Microsoft.UI.ColorHelper.FromArgb(255, shade, shade, (byte)(shade + 6)));
            }
            input.ActualThemeChanged += (_, _) => UpdateBorder();
            input.PointerEntered += (_, _) => { hovered = true; UpdateBorder(); };
            input.PointerExited += (_, _) => { hovered = false; UpdateBorder(); };
            input.Unloaded += (_, _) => { hovered = false; UpdateBorder(); };
            input.GotFocus += (_, _) => UpdateBorder();
            input.LostFocus += (_, _) => UpdateBorder();
            UpdateBorder();
            if (view is Entry { IsPassword: false } or Editor)
                input.Padding = new Microsoft.UI.Xaml.Thickness(12, 7, 12, 7);
            else if (view is Picker or DatePicker)
                input.Padding = new Microsoft.UI.Xaml.Thickness(12, 0, 8, 0);
            if (view is Picker)
            {
                input.VerticalAlignment = Xaml.VerticalAlignment.Stretch;
                input.VerticalContentAlignment = Xaml.VerticalAlignment.Center;
            }
        }
        if (view is Button && field is Microsoft.UI.Xaml.Controls.Button button)
        {
            if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue("WorkspaceButtonTemplate", out var template)
                && template is Microsoft.UI.Xaml.Controls.ControlTemplate buttonTemplate)
                button.Template = buttonTemplate;
        }
    }
}
