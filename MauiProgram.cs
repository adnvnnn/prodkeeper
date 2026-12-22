using Microsoft.Extensions.DependencyInjection;
using ProdKeeper.Core;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Input;
using System.Reflection;
using NativeElement = Microsoft.UI.Xaml.UIElement;

namespace ProdKeeper;

public static class MauiProgram
{
    // WinUI exposes the per-element cursor through a protected property.
    private static readonly PropertyInfo? CursorProperty = typeof(NativeElement)
        .GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Lazy<InputSystemCursor> Hand = new(() =>
        InputSystemCursor.Create(InputSystemCursorShape.Hand));

    private static void ApplyCursor(IElementHandler handler, IElement element)
    {
        if (element is not View view || handler.PlatformView is not NativeElement native)
            return;
        if (view is Button or Picker or DatePicker or Switch or CheckBox ||
            view.GestureRecognizers.OfType<TapGestureRecognizer>().Any())
            CursorProperty?.SetValue(native, view.IsEnabled ? Hand.Value : null);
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
                        CursorProperty?.SetValue(item, item.IsEnabled ? Hand.Value : null);
            }

            UpdateOptions();
            dropdown.DispatcherQueue.TryEnqueue(() => UpdateOptions());
        };
    }

    public static MauiApp CreateMauiApp()
    {
        PickerHandler.Mapper.AppendToMapping(nameof(IPicker.Title), FieldFeedback.MapPickerTitle);
        ViewHandler.ViewMapper.AppendToMapping(nameof(IView.IsEnabled), ApplyCursor);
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
