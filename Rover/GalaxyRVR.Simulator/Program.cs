using GalaxyRVR.Simulator;

// A stand-in for a GalaxyRVR running galaxy-rvr v2 firmware behind ESP32-CAM firmware 1.4.2.
//
//   dotnet run --project tools/GalaxyRVR.Simulator                 control ws://localhost:8765, video http://localhost:9000/mjpg
//   dotnet run --project tools/GalaxyRVR.Simulator -- --lan        also reachable from other machines
//   dotnet run --project tools/GalaxyRVR.Simulator -- --help
//
// It is written independently of GalaxyRVR.Core on purpose: the training series rebuilds Core,
// and the simulator has to keep working while that code is half finished.

var options = SimulatorOptions.Parse(args);
if (options is null)
{
    SimulatorOptions.PrintHelp();
    return;
}

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(kestrel =>
{
    foreach (var port in new[] { options.ControlPort, options.VideoPort })
    {
        if (options.Lan)
            kestrel.ListenAnyIP(port);
        else
            kestrel.ListenLocalhost(port);
    }
});

var simulation = new RoverSimulation(options);
var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });

// The control WebSocket lives at the root of the control port, like the ESP32-CAM's server.
app.Map("/", (HttpContext context) => context.WebSockets.IsWebSocketRequest
        ? ControlConnection.RunAsync(context, simulation, options)
        : Results.Text($"GalaxyRVR simulator: connect a WebSocket to ws://{context.Request.Host}/").ExecuteAsync(context))
    .RequireHost($"*:{options.ControlPort}");

app.MapGet("/mjpg", (HttpContext context) => VideoStream.RunAsync(context, simulation, options))
    .RequireHost($"*:{options.VideoPort}");

using var stopping = new CancellationTokenSource();
var physics = simulation.RunAsync(stopping.Token);

// Arrow keys in this window move the rover by hand, to test the sensors without driving.
if (!Console.IsInputRedirected)
{
    _ = Task.Run(async () =>
    {
        while (!stopping.IsCancellationRequested)
        {
            if (!Console.KeyAvailable)
            {
                await Task.Delay(30);
                continue;
            }
            switch (Console.ReadKey(intercept: true).Key)
            {
                case ConsoleKey.UpArrow: simulation.Nudge(5, 0); break;
                case ConsoleKey.DownArrow: simulation.Nudge(-5, 0); break;
                case ConsoleKey.LeftArrow: simulation.Nudge(0, -15); break;
                case ConsoleKey.RightArrow: simulation.Nudge(0, 15); break;
            }
        }
    });
}

var host = options.Lan ? "<this PC's IP>" : "localhost";
Console.WriteLine($"""
    GalaxyRVR simulator ({options.Name}, emulating ESP32-CAM firmware 1.4.2)
      Control  ws://{host}:{options.ControlPort}
      Video    http://{host}:{options.VideoPort}/mjpg
      Text keep-alive timeout: {(options.KeepAliveTimeout > TimeSpan.Zero ? $"{options.KeepAliveTimeout.TotalSeconds:0.#} s" : "off")}
    Arrow keys move the rover by hand. Press Ctrl+C to stop.

    """);

await app.RunAsync();
stopping.Cancel();
await physics;
