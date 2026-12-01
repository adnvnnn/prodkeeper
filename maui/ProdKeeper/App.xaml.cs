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
        var window = new Window(new NavigationPage(services.GetRequiredService<MainPage>())) { Title = "ProdKeeper", Width = 1080, Height = 780 };
        window.Destroying += (_, _) => profile.Dispose();
        return window;
    }
}
