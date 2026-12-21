using Microsoft.Extensions.DependencyInjection;
using ProdKeeper.Core;

namespace ProdKeeper;

public partial class App : Application
{
    private readonly IServiceProvider services;
    private readonly EncryptedProfile profile;

    public App(IServiceProvider services, EncryptedProfile profile)
    {
        InitializeComponent();
        this.services = services;
        this.profile = profile;
    }

    private const string ThemeKey = "appearance.theme";

    private static AppTheme ResolveTheme(string? theme) => theme switch
    {
        "light" => AppTheme.Light,
        "system" => AppTheme.Unspecified,
        _ => AppTheme.Dark
    };

    internal void ApplyProfileTheme(string? theme)
    {
        UserAppTheme = ResolveTheme(theme);
        // Only the appearance preference is available before the profile is unlocked.
        try { Preferences.Default.Set(ThemeKey, theme ?? "dark"); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try { UserAppTheme = ResolveTheme(Preferences.Default.Get(ThemeKey, "dark")); }
        catch (Exception) { UserAppTheme = AppTheme.Dark; }
        var titleBar = new TitleBar { Title = "ProdKeeper" };
        titleBar.SetAppThemeColor(TitleBar.BackgroundColorProperty, Color.FromArgb("#ECECEC"), Color.FromArgb("#222222"));
        titleBar.SetAppThemeColor(TitleBar.ForegroundColorProperty, Color.FromArgb("#262626"), Color.FromArgb("#EAEAEA"));
        var window = new Window(new NavigationPage(services.GetRequiredService<MainPage>()))
        {
            Title = titleBar.Title,
            TitleBar = titleBar,
            Width = 1080,
            Height = 780
        };
        window.Destroying += (_, _) =>
        {
            services.GetRequiredService<MainPage>().Shutdown();
            profile.Dispose();
        };
        return window;
    }
}
