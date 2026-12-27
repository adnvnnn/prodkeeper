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
            void ApplyPickerStyle()
            {
                combo.Header = null;
                combo.HeaderTemplate = null;
                combo.MaxDropDownHeight = 200;
                if (!Accessibility.HighContrast &&
                    Xaml.Application.Current.Resources.TryGetValue("WorkspaceOption", out var option) && option is Xaml.Style style &&
                    combo.ItemContainerStyle != style)
                    combo.ItemContainerStyle = style;
            }
            ApplyPickerStyle();
            combo.Loaded += (_, _) =>
            {
                ApplyPickerStyle();
                RemoveSplitAnimation(combo);
                // Keep the popup on the same XAML input surface so option cursors take effect.
                if (VisualTreeHelper.GetChildrenCount(combo) > 0 && VisualTreeHelper.GetChild(combo, 0) is NativeElement root &&
                    root.FindName("Popup") is Xaml.Controls.Primitives.Popup popup)
                    popup.ShouldConstrainToRootBounds = true;
            };
            combo.DropDownOpened += (_, _) =>
            {
                ApplyPickerStyle();
                KeepDropdownBelow(combo);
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

    private static void RemoveSplitAnimation(Xaml.Controls.ComboBox combo)
    {
        combo.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(combo) == 0 ||
            VisualTreeHelper.GetChild(combo, 0) is not NativeElement root)
            return;

        // Keep WinUI selection and focus states, but skip the center-out reveal.
        foreach (var group in Xaml.VisualStateManager.GetVisualStateGroups(root))
        {
            if (group.Name != "DropDownStates") continue;
            foreach (var state in group.States)
            {
                if (state.Storyboard is not { } storyboard) continue;
                for (var i = storyboard.Children.Count - 1; i >= 0; i--)
                    if (storyboard.Children[i] is SplitOpenThemeAnimation or SplitCloseThemeAnimation)
                        storyboard.Children.RemoveAt(i);
            }
        }
    }

    // Open the list below the field, and keep the field text visible while it is open.
    private static void KeepDropdownBelow(Xaml.Controls.ComboBox combo)
    {
        void PositionPopup()
        {
            if (!combo.IsDropDownOpen || VisualTreeHelper.GetChildrenCount(combo) == 0 ||
                VisualTreeHelper.GetChild(combo, 0) is not NativeElement root ||
                root.FindName("Popup") is not Xaml.Controls.Primitives.Popup popup)
                return;
            var height = (popup.Child as NativeElement)?.ActualHeight ?? 0;
            var top = combo.TransformToVisual(null).TransformPoint(default).Y;
            var space = combo.XamlRoot.Size.Height - top - combo.ActualHeight;
            popup.VerticalOffset = height + 4 > space && top > space && height > 0
                ? -height - 4 : combo.ActualHeight + 4;
        }
        PositionPopup();
        ShowOpenValue(combo);
        combo.DispatcherQueue.TryEnqueue(() => PositionPopup());
    }

    private static void ShowOpenValue(Xaml.Controls.ComboBox combo)
    {
        if (VisualTreeHelper.GetChildrenCount(combo) > 0 &&
            VisualTreeHelper.GetChild(combo, 0) is NativeElement root &&
            root.FindName("ContentPresenter") is Xaml.Controls.ContentPresenter presenter)
            presenter.Content = combo.SelectedItem?.ToString() ?? combo.PlaceholderText ?? "";
    }

}
