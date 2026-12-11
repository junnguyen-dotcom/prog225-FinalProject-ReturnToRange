using ClassesGUI.Services;
using Microsoft.Extensions.Logging;
using UserProject;

namespace ClassesGUI;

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

		//Lab 4: the app no longer touches JSON files. It talks to UserApi over HTTP.
		//The Android emulator reaches your PC's "localhost" at 10.0.2.2
		string apiBase = DeviceInfo.Platform == DevicePlatform.Android
			? "http://10.0.2.2:5200/ "
			: "http://localhost:5200/";
		builder.Services.AddSingleton(new HttpClient { BaseAddress = new Uri(apiBase) });
		builder.Services.AddSingleton<AuthService>();
        builder.Services.AddSingleton<UserApiClient>();
		builder.Services.AddSingleton<UserSession>();


#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
