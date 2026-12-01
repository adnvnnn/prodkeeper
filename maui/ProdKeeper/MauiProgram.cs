using Microsoft.Extensions.DependencyInjection;
using ProdKeeper.Core;

namespace ProdKeeper;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>();
        builder.Services.AddSingleton(_ => new EncryptedProfile(Path.Combine(FileSystem.AppDataDirectory, "profile.pkbak")));
        builder.Services.AddSingleton<MainPage>();
        return builder.Build();
    }
}
