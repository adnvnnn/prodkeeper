using Microsoft.Extensions.DependencyInjection;
using ProdKeeper.Core;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Input;
using System.Reflection;
using NativeElement = Microsoft.UI.Xaml.UIElement;
using Microsoft.UI.Xaml.Media;
using Native = Microsoft.UI.Xaml.Controls;

namespace ProdKeeper;

public static class MauiProgram
{
    // WinUI exposes the per-element cursor through a protected property.
    private static readonly PropertyInfo? CursorProperty = typeof(NativeElement)
        .GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Lazy<InputSystemCursor> Hand = new(() =>
        InputSystemCursor.Create(InputSystemCursorShape.Hand));

    private static void AttachCursor(IElementHandler handler, IElement element)
    {
        if (element is not View view || view is BoxView ||
            handler.PlatformView is not Microsoft.UI.Xaml.FrameworkElement native)
            return;
        if (view is not (Button or ImageButton or Picker or DatePicker or TimePicker or Switch or CheckBox or RadioButton)
            && !view.GestureRecognizers.OfType<TapGestureRecognizer>().Any())
            return;

        void Refresh()
        {
            var enabled = view.IsEnabled && !view.InputTransparent && native is not Native.Control { IsEnabled: false };
            SetCursor(native, enabled);
        }

        native.Loaded += (_, _) => Refresh();
        native.PointerEntered += (_, _) => Refresh();
        if (native is Native.Control control)
            control.IsEnabledChanged += (_, _) => Refresh();
        Refresh();
    }

    private static void SetCursor(NativeElement root, bool enabled)
    {
        CursorProperty?.SetValue(root, enabled ? Hand.Value : null);
        // Template content and labels can supply a cursor of their own.
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is not NativeElement child || !child.IsHitTestVisible)
                continue;
            if (child is Native.TextBox or Native.PasswordBox or Native.RichEditBox or Native.ScrollViewer
                or Native.Primitives.ScrollBar or Native.ComboBox)
                continue;
            SetCursor(child, enabled && child is not Native.Control { IsEnabled: false });
        }
    }

    private static readonly Microsoft.UI.Xaml.Input.PointerEventHandler OptionMoved = OnOptionMoved;

    private static void AttachPickerCursor(IElementHandler handler, IElement element)
    {
        if (element is not Picker || handler.PlatformView is not Microsoft.UI.Xaml.Controls.ComboBox picker)
            return;

        // The popup has its own visual tree. Rows can be realized after it opens.
        picker.DropDownOpened += static (sender, _) =>
        {
            if (sender is not Microsoft.UI.Xaml.Controls.ComboBox dropdown) return;
            void UpdateOptions()
            {
                if (!dropdown.IsDropDownOpen || dropdown.ItemsPanelRoot is not { } panel)
                    return;
                panel.RemoveHandler(NativeElement.PointerMovedEvent, OptionMoved);
                panel.AddHandler(NativeElement.PointerMovedEvent, OptionMoved, true);
                foreach (var child in panel.Children)
                    if (child is Native.ComboBoxItem item)
                        RefreshOption(item);
            }

            UpdateOptions();
            dropdown.DispatcherQueue.TryEnqueue(() => UpdateOptions());
        };
    }

    private static void OnOptionMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        for (var node = args.OriginalSource as Microsoft.UI.Xaml.DependencyObject;
             node != null && !ReferenceEquals(node, sender); node = VisualTreeHelper.GetParent(node))
        {
            if (node is not Native.ComboBoxItem item) continue;
            if (item.IsEnabled && args.OriginalSource is NativeElement source &&
                !ReferenceEquals(CursorProperty?.GetValue(source), Hand.Value))
                RefreshOption(item);
            break;
        }
    }

    private static void RefreshOption(Native.ComboBoxItem item)
    {
        item.IsEnabledChanged -= OnOptionEnabledChanged;
        item.IsEnabledChanged += OnOptionEnabledChanged;
        item.Loaded -= OnOptionLoaded;
        item.Loaded += OnOptionLoaded;
        SetCursor(item, item.IsEnabled);
    }

    private static void OnOptionLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        if (sender is Native.ComboBoxItem item) SetCursor(item, item.IsEnabled);
    }

    private static void OnOptionEnabledChanged(object sender, Microsoft.UI.Xaml.DependencyPropertyChangedEventArgs args)
    {
        if (sender is Native.ComboBoxItem item) SetCursor(item, item.IsEnabled);
    }

    public static MauiApp CreateMauiApp()
    {
        PickerHandler.Mapper.AppendToMapping(nameof(IPicker.Title), FieldFeedback.MapPickerTitle);
        ViewHandler.ViewMapper.AppendToMapping("InteractiveCursor", AttachCursor);
        ViewHandler.ViewMapper.AppendToMapping("PickerCursor", AttachPickerCursor);
        ViewHandler.ViewMapper.AppendToMapping("FieldFeedback", FieldFeedback.Attach);
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>();
        builder.ConfigureMauiHandlers(handlers =>
            handlers.AddHandler<Microsoft.Maui.Controls.Layout, WindowsLayoutHandler>());
        builder.Services.AddSingleton(_ => new EncryptedProfile(Path.Combine(FileSystem.AppDataDirectory, "profile.pkbak")));
        builder.Services.AddSingleton(provider =>
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var previous = new[] { "ProdKeeper", "prodkeeper" }.Select(name => Path.Combine(roaming, name))
                .FirstOrDefault(path => !string.IsNullOrEmpty(roaming) && EncryptedProfile.HasPreviousProfile(path));
            return new MainPage(provider.GetRequiredService<EncryptedProfile>(), previous);
        });
        return builder.Build();
    }
}
