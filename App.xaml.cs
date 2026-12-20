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

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var titleBar = new TitleBar { Title = "ProdKeeper" };
        titleBar.SetAppThemeColor(TitleBar.BackgroundColorProperty, Color.FromArgb("#F6F6F7"), Color.FromArgb("#0A0A0B"));
        titleBar.SetAppThemeColor(TitleBar.ForegroundColorProperty, Color.FromArgb("#151517"), Color.FromArgb("#EDEDEF"));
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
