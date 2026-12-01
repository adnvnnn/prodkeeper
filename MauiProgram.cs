using Microsoft.Extensions.DependencyInjection;
using ProdKeeper.Core;

namespace ProdKeeper;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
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
