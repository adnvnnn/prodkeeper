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

    private static void AttachPickerCursor(IElementHandler handler, IElement element)
    {
        if (element is not Picker || handler.PlatformView is not Microsoft.UI.Xaml.Controls.ComboBox picker)
            return;

        // The popup has its own visual tree. Its panel also covers recycled options.
        picker.DropDownOpened += static (sender, _) =>
        {
            if (sender is not Microsoft.UI.Xaml.Controls.ComboBox dropdown) return;
            void UpdateOptions()
            {
                if (!dropdown.IsDropDownOpen || dropdown.ItemsPanelRoot is not { } panel)
                    return;
                CursorProperty?.SetValue(panel, Hand.Value);
                foreach (var child in panel.Children)
                    if (child is Microsoft.UI.Xaml.Controls.ComboBoxItem item)
                    {
                        item.PointerEntered -= OnOptionEntered;
                        item.PointerEntered += OnOptionEntered;
                        SetCursor(item, item.IsEnabled);
                    }
            }

            UpdateOptions();
            dropdown.DispatcherQueue.TryEnqueue(() => UpdateOptions());
        };
    }

    private static void OnOptionEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        if (sender is Native.ComboBoxItem item)
            SetCursor(item, item.IsEnabled);
    }

    public static MauiApp CreateMauiApp()
    {
        PickerHandler.Mapper.AppendToMapping(nameof(IPicker.Title), FieldFeedback.MapPickerTitle);
        ViewHandler.ViewMapper.AppendToMapping("InteractiveCursor", AttachCursor);
        ViewHandler.ViewMapper.AppendToMapping("PickerCursor", AttachPickerCursor);
        ViewHandler.ViewMapper.AppendToMapping("FieldFeedback", FieldFeedback.Attach);
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>();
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
