namespace GalaxyRVR.Simulator;

public sealed record SimulatorOptions
{
    public int ControlPort { get; init; } = 8765;
    public int VideoPort { get; init; } = 9000;
    public string Name { get; init; } = "GalaxyRVR-SIM";
    public bool Lan { get; init; }

    /// <summary>
    /// ESP32-CAM firmware 1.4.2 treats a client as gone after this long without a TEXT message,
    /// and binary frames don't count. Zero turns the check off (like camera firmware 1.5+).
    /// </summary>
    public TimeSpan KeepAliveTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Print every frame received, not just state changes.</summary>
    public bool Verbose { get; init; }

    /// <summary>Returns null when help was requested or an argument is invalid.</summary>
    public static SimulatorOptions? Parse(string[] args)
    {
        var options = new SimulatorOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--port" when int.TryParse(Next(), out var port):
                    options = options with { ControlPort = port };
                    break;
                case "--video-port" when int.TryParse(Next(), out var port):
                    options = options with { VideoPort = port };
                    break;
                case "--name" when Next() is { } name:
                    options = options with { Name = name };
                    break;
                case "--keepalive" when double.TryParse(Next(), out var seconds):
                    options = options with { KeepAliveTimeout = TimeSpan.FromSeconds(seconds) };
                    break;
                case "--lan":
                    options = options with { Lan = true };
                    break;
                case "--verbose" or "-v":
                    options = options with { Verbose = true };
                    break;
                default:
                    if (args[i] is not ("--help" or "-h" or "-?"))
                        Console.Error.WriteLine($"Unknown or incomplete argument: {args[i]}");
                    return null;
            }
        }
        return options;
    }

    public static void PrintHelp() => Console.WriteLine("""
        GalaxyRVR simulator

        Options:
          --port <n>          Control WebSocket port (default 8765, what firmware 1.4.2 really uses)
          --video-port <n>    MJPEG port (default 9000)
          --name <text>       Name sent in the hello message (default GalaxyRVR-SIM)
          --keepalive <sec>   Text keep-alive timeout, 0 = off (default 2, like firmware 1.4.2)
          --lan               Listen on all network interfaces, not just this PC
          -v, --verbose       Log every frame received
        """);
}
