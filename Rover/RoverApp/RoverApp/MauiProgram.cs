using Microsoft.Extensions.Logging;
using RoverProject;
using RoverApp.Services;

namespace RoverApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();
        // Use UserApi running on this same Windows computer.
        builder.Services.AddSingleton(new HttpClient
        {
            BaseAddress = new Uri("http://localhost:5200/")
        });

        // Share one API client, including its access token, across the app.
        builder.Services.AddSingleton<RoverApiClient>();

        // ONE Rover for the whole app. Every page that asks for a Rover
        // (@inject Rover Rover) gets this same object, and so the same connection.
        builder.Services.AddSingleton<Rover>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
