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
        if (!string.IsNullOrEmpty(picker.Title))
            Xaml.Automation.AutomationProperties.SetName(combo, picker.Title);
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

    private static void KeepUniformOutline(Xaml.Controls.Control input)
    {
        if (VisualTreeHelper.GetChildrenCount(input) == 0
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
            combo.MaxDropDownHeight = 200;
            if (!Accessibility.HighContrast &&
                Xaml.Application.Current.Resources.TryGetValue("WorkspaceOption", out var option) && option is Xaml.Style style)
                combo.ItemContainerStyle = style;
            combo.DropDownOpened += static (sender, _) =>
            {
                if (sender is Xaml.Controls.ComboBox picker)
                    KeepDropdownBelow(picker);
            };
            combo.SelectionChanged += static (sender, _) =>
            {
                if (sender is Xaml.Controls.ComboBox { IsDropDownOpen: true } open)
                    ShowOpenValue(open);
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
            // Dynamically created fields can receive focus before Loaded.
            input.ApplyTemplate();
            KeepUniformOutline(input);
            var hovered = false;
            input.Loaded += (_, _) =>
            {
                KeepUniformOutline(input);
                UpdateBorder();
            };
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
            if (view is Picker or DatePicker)
            {
                if (view is DatePicker)
                    input.MinWidth = 0;
                input.VerticalAlignment = Xaml.VerticalAlignment.Stretch;
                input.VerticalContentAlignment = Xaml.VerticalAlignment.Center;
            }
        }
        if (view is Button && field is Microsoft.UI.Xaml.Controls.Button button)
        {
            var key = view.StyleId is "Breadcrumb" or "PlainIcon" ? "PlainButtonTemplate" : "WorkspaceButtonTemplate";
            if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var template)
                && template is Microsoft.UI.Xaml.Controls.ControlTemplate buttonTemplate)
                button.Template = buttonTemplate;
        }
    }

    // Open the list below the field, and keep the field text visible while it is open.
    private static void KeepDropdownBelow(Xaml.Controls.ComboBox combo)
    {
        ShowOpenValue(combo);
        combo.DispatcherQueue.TryEnqueue(() =>
        {
            if (combo.IsDropDownOpen && FindDescendant<Xaml.Controls.Primitives.Popup>(combo) is { } popup)
                popup.VerticalOffset = combo.ActualHeight + 4;
        });
    }

    private static void ShowOpenValue(Xaml.Controls.ComboBox combo)
    {
        if (FindDescendant<Xaml.Controls.ContentPresenter>(combo, skipPopup: true) is { } presenter)
            presenter.Content = combo.SelectedItem?.ToString() ?? combo.PlaceholderText ?? "";
    }

    private static T? FindDescendant<T>(Xaml.DependencyObject root, bool skipPopup = false)
        where T : Xaml.FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            if (skipPopup && child is Xaml.Controls.Primitives.Popup)
                continue;
            if (FindDescendant<T>(child, skipPopup) is { } found)
                return found;
        }
        return null;
    }
}
