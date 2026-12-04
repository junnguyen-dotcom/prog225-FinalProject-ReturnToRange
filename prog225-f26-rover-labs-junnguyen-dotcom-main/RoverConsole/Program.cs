using RoverProject;
using RoverProject.Sensors;
using RoverProject.Actuators;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Reflection;

////   dotnet run --project RoverConsole                  (simulator on this workstation)
////   dotnet run --project RoverConsole -- 192.168.4.1   (a real rover, once you have joined its Wi-Fi)

//Lab R4 page 9
//using RoverProject;
//await using var rover = new Rover();
//await rover.ConnectAsync("localhost");
//rover.Tilt.TiltTo(30);
//await Task.Delay(3000);

//rover.Drive(60, 60);
//var start = DateTime.Now;
//while (rover.Motors.IsMoving) await Task.Delay(10);
//Console.WriteLine($"Stopped by itself after {(DateTime.Now - start).TotalMicroseconds}");

//Lab 3
//var drive = new DriveTrain();
//var tilt = new TiltServo();
//var lights = new LightStrip();
//drive.Changed += a => Console.WriteLine($"changed: {a}");

//drive.Forward(50);
//Console.WriteLine(Frame.ToHex(drive.ToPayLoad()));
//drive.Drive(150, -50);
//Console.WriteLine(Frame.ToHex(drive.ToPayLoad()));
//drive.Drive(150, -50);  // the same again
//tilt.TiltTo(200);
//Console.WriteLine(tilt);
//RgbColor.TryParse("orange", out var orange);
//lights.SetColor(orange);
//Console.WriteLine(lights);
//Console.WriteLine(Frame.ToHex(Actuator.ToFrame(drive, tilt, lights).ToBytes()));

//Comment out this section on Nov 30
////Lab R2+3
//string host = args.Length > 0 ? args[0] : RoverConnection.SimulatorHost;


////Every sensors (Lab R2) and every actuator (this lab), each in a list of its base type.
//List<Sensor> sensors = [new UltrasonicSensor(), new IrObstacleSensor(Side.Left),
//    new IrObstacleSensor(Side.Right), new BatteryMonitor()];


//var decoder = new TelemetryDecoder(sensors);

//var drive = new DriveTrain();
//var tilt = new TiltServo();
//var headlight = new Headlight();
//var lights = new LightStrip();
//var buzzer = new Buzzer(); // question 6 in lab R3
//List<Actuator> actuators = [drive, tilt, headlight, buzzer];
//foreach (var actuator in actuators)
//{
//    actuator.Changed += a => Console.WriteLine($"   -> {a}");
//}

string host = args.Length > 0 ? args[0] : RoverConnection.SimulatorHost;
await using var rover = new Rover();

rover.InfoReceived += info => Console.WriteLine($"Hello from {info.Name} ({info.Type}), video at {info.Video}");

rover.Disconnected += reason => Console.WriteLine($"*** {reason}");
//rover.FrameReceived += decoder.Decode; // every frame now updates the sensors. Nov 30

Console.WriteLine($"Connecting to {host}...");
try
{
    await rover.ConnectAsync(host);
}
catch (Exception ex)
{
    Console.WriteLine($"Could not connect: {ex.Message}");
    return;
}
Console.WriteLine($"Connected. Type 'help' for commands.");
//Console.WriteLine($"Connected on port {rover.Port}. Type 'help' for commands."); Nov 30
while (true)
{
    Console.Write("> ");
    string[] parts = (Console.ReadLine() ?? "quit").Trim().ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0)
    {
        continue;
    }
    switch (parts[0])
    {
        case "help":
            Console.WriteLine("  keys                  drive from the keyboard (W A S D, space, Esc)");
            Console.WriteLine("  go <l> <r> <ms>       drive for a time, e.g. 'go 50 50 1500'");
            Console.WriteLine("  explore <seconds>     drive on your own, turning away from obstacles");
            Console.WriteLine("  stop | tilt <0-140> | lamp on|off | color <c>");
            Console.WriteLine("  status | dash | info | stats | quit");
            Console.WriteLine("  snap | video");
            break;

        case "keys": await KeyboardDriveAsync(rover);
            break;

        case "go" when Numbers(parts, 3, out var n):
            await GoAsync(rover, n[0], n[1], TimeSpan.FromMilliseconds(n[2]));
            break;

        case "explore" when Numbers(parts, 1, out var n):
            await ExploreAsync(rover, TimeSpan.FromSeconds(n[0]));
            break;

        case "stop":
            rover.Stop();
            break;

        //Camera
        case "snap" when rover.Camera is { } camera:
            try
            {
                string path = await camera.SaveSnapshotAsync("snapshots");
                Console.WriteLine($" Saved {Path.GetFullPath(path)}");
            }
            catch (TimeoutException ex)
            {
                Console.WriteLine($" {ex.Message}");
            }
            break;

        case "video" when rover.Camera is { } camera: await VideoRateAsync(camera); break;

        //No SendAsync any more: change the object, and the send loop delivers it.
        case "tilt" when Numbers(parts, 1, out var n):
            rover.Tilt.TiltTo(n[0]);
            break;

        case "lamp" when parts.Length == 2 && parts[1] is "on" or "off":
            rover.Headlight.Set(parts[1] == "on");
            break;

        case "color" when parts.Length == 2 && RgbColor.TryParse(parts[1], out var color):
           rover.Lights.SetColor(color);
            break;

        case "status":
            foreach (Actuator a in rover.Actuators) 
            {
                Console.WriteLine($"  {a}");
            }
            foreach (Sensor s in rover.Sensors)
            {
                Console.WriteLine($"  {s}");
            }
            break;

        case "dash":
            await DashboardAsync(rover, TimeSpan.FromSeconds(5));
            break;

        case "info":
            Console.WriteLine(rover.Info is { } i ? $" {i.Name}, {i.Type}, {i.Video}" : " No hello message yet.");
            break;

        case "stats":
            Console.WriteLine($" received {rover.FramesReceived}, bad {rover.BadFrames}");
            break;

        case "quit":
            return; //await using disposes the rover, which stops it

        default:
            Console.WriteLine(" Unknown command, or wrong numbers. Type 'help'");
            break;
    }
}
//Keep calling Drive for the whole time; when the calls stop, so does the rover
static async Task GoAsync(Rover rover, int left, int right, TimeSpan howLong)
{
    var end = DateTime.Now + howLong;
    while (DateTime.Now < end && !KeyPressed())
    {
        rover.Drive(left, right);
        await Task.Delay(100);
    }
    rover.Stop();
}

//The rover makes its own decisions from its sensors: forward when clear, turn when not.
static async Task ExploreAsync(Rover rover, TimeSpan howLong)
{
    Console.WriteLine("   Exploring. Press any key to stop.");
    var end = DateTime.Now + howLong;
    while (DateTime.Now < end && !KeyPressed())
    {
        if (rover.IrLeft.ObstacleDetected)
        {
            rover.Drive(40, -40); //something on the left: turn right
        }
        else if (rover.IrRight.ObstacleDetected || rover.Distance.IsCloserThan(30))
        {
            rover.Drive(-40, 40); //something on the right or ahead: turn left
        }
        else
        {
            rover.Drive(45, 45);
        }
        await Task.Delay(100);
    }
    rover.Stop();
    Console.WriteLine("    Stopped.");
}

//Hold a key to drive. Letting go stops the rover within DriveTimeout: the dead-man rule.
static async Task KeyboardDriveAsync(Rover rover)
{
    if (Console.IsInputRedirected)
    {
        Console.WriteLine("   'keys' needs a real keyboard.");
        return;
    }
    Console.WriteLine("   Hold W/S to drive, A/D to turn, Space stops, +/- power, Up/Down tilt, L lamp, Esc leaves.");

    int power = 50;

    while (true)
    {
        while (Console.KeyAvailable)
        {
            switch (Console.ReadKey(intercept: true).Key)
            {
                case ConsoleKey.W: rover.Drive(power, power); break;
                case ConsoleKey.S: rover.Drive(-power, -power); break;
                case ConsoleKey.A: rover.Drive(-power, power); break;
                case ConsoleKey.D: rover.Drive(power, -power); break;
                case ConsoleKey.Spacebar: rover.Stop() ; break;
                case ConsoleKey.OemPlus or ConsoleKey.Add:
                    power = Math.Min(power + 10, DriveTrain.MaxPower);
                    break;
                case ConsoleKey.OemMinus or ConsoleKey.Subtract:
                    power = Math.Max(power - 10, 20);
                    break;
                case ConsoleKey.UpArrow: rover.Tilt.TiltBy(5); break;
                case ConsoleKey.DownArrow: rover.Tilt.TiltBy(-5); break;
                case ConsoleKey.L: rover.Headlight.Toggle(); break;
                case ConsoleKey.Escape:
                    rover.Stop();
                    Console.WriteLine();
                    return;
            }
        }
        Console.Write($"\r {rover.Motors.Describe(),-14} power {power,3} tilt {rover.Tilt.Angle,3} {rover.Distance.Describe(),-14}");
        await Task.Delay(50);
    }
}
static async Task DashboardAsync(Rover rover, TimeSpan howLong)
{
    var end = DateTime.Now + howLong;
    while(DateTime.Now < end)
    {
        string line = string.Join(" | ", rover.Sensors.Select(s => $"{s.Name}: {(s.HasReading ? s.Describe() : "-")}"));
        Console.WriteLine($"  {rover.Motors.Describe(),-12} {line}");
        await Task.Delay(500);
    }
}

//True (and the key is used up) if a key has been pressed 
static bool KeyPressed()
{
    if (Console.IsInputRedirected || !Console.KeyAvailable)
    {
        return false;
    }
    Console.ReadKey(intercept: true);
    return true;
}

static bool Numbers(string[] parts, int count, out int[] numbers)
{
    numbers = new int[count];
    if (parts.Length != count + 1)
    {
        return false;
    }
    for (int i =0; i < count; i++)
    {
        if (!int.TryParse(parts[i + 1], out numbers[i]))
        {
            return false;
        }
        
    }
    return true;
}

//Many listensers, one stream: count frames through the event while the camera runs.
static async Task VideoRateAsync(Camera camera)
{
    int frames = 0;
    void Count(byte[] jpeg) => Interlocked.Increment(ref frames);

    camera.FrameReceived += Count;
    camera.Start();
    for (int second = 1; second <5; second++)
    {
        await Task.Delay(1000);
        int fps = Interlocked.Exchange(ref frames, 0);
        Console.WriteLine($" {fps,2} frames/s{(camera.LastError is { } e ? $" ({e})" : "")}");
    }
    camera.FrameReceived -= Count;
}

////One frame with one or more actuators in it. The actuators say WHAT to send; the connection sends it.
//Task SendAsync(params Actuator[] devices) => rover.SendAsync(Actuator.ToFrame(devices));

//try
//{
//    while (true)
//    {
//        Console.Write("> ");
//        string[] parts = (Console.ReadLine() ?? "quit").Trim().ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries);
//        if (parts.Length == 0)
//        {
//            continue;
//        }

//        switch (parts[0])
//        {
//            case "help":
//                Console.WriteLine("  drive <l> <r>    both motors, -100..100");
//                Console.WriteLine("  forward|back <p> both motors the same way    spin <p> turn on the spot");
//                Console.WriteLine("  stop             stop the mototrs");
//                Console.WriteLine("  tilt <0-140>     tilt the camera              lamp on|off");
//                Console.WriteLine("  color  <c>       lights: red, blue, off, #FF8000   .....");
//                Console.WriteLine("  buzzer on|off");
//                Console.WriteLine("  actuators        every actuator, and one frame that sets them all");
//                Console.WriteLine("  sensors | dash | info | stats | quit");
//                break;

//            case "drive" when Numbers(parts, 2, out var n):
//                drive.Drive(n[0], n[1]);
//                await SendAsync(drive);
//                break;

//            case "forward" when Numbers(parts, 1, out var n):
//                drive.Forward(n[0]);
//                await SendAsync(drive);
//                break;

//            case "back" when Numbers(parts, 1, out var n):
//                drive.Backward(n[0]);
//                await SendAsync(drive);
//                break;

//            case "spin" when Numbers(parts, 1, out var n):
//                drive.Spin(n[0]);
//                await SendAsync(drive);
//                break;

//            case "stop": drive.Stop(); await SendAsync(drive); break;

//            case "tilt" when Numbers(parts, 1, out var n):
//                tilt.TiltTo(n[0]);
//                await SendAsync(tilt);
//                break;

//            case "lamp" when parts.Length == 2 && parts[1] is "on" or "off":
//                headlight.Set(parts[1] == "on");
//                await SendAsync(headlight);
//                break;

//            case "color" when parts.Length == 2 && RgbColor.TryParse(parts[1], out var color):
//                lights.SetColor(color);
//                await SendAsync(lights);
//                break;

//            case "buzzer" when parts.Length == 2 && parts[1] is "on" or "off":
//                buzzer.Set(parts[1] == "on");
//                await SendAsync(buzzer);
//                break;

//            case "actuators":
//                foreach (Actuator a in actuators)
//                {
//                    Console.WriteLine($"  {a}");
//                }
//                Console.WriteLine($"  as one frame: {Frame.ToHex(Actuator.ToFrame([.. actuators]).ToBytes())}");
//                break;

//            case "sensors":
//                //Polymorphism: one loop, four kinds of sensor, each describing itself.
//                foreach (Sensor s in sensors)
//                {
//                    Console.WriteLine($"  {s}");
//                }
//                break;

//            case "dash":
//                await DashboardAsync(sensors, drive, TimeSpan.FromSeconds(5));
//                break;

//            case "info":
//                Console.WriteLine(rover.Info is { } i ? $" {i.Name}, {i.Type}, {i.Video}" : " No hello message yet.");
//                break;

//            case "stats":
//                Console.WriteLine($" received {rover.FramesReceived}, dropped {rover.FramesDropped}, bad {decoder.BadFrames}");
//                break;

//            case "quit":
//                return;

//            default:
//                Console.WriteLine(" Unknown command. Type 'help'");
//                break;
//        }
//    }
//}
//finally
//{
//    //However the program ends, try to leave the rover stopped. This must never throw.
//    try
//    {
//        drive.Stop();
//        if (rover.IsConnected)
//        {
//            await SendAsync(drive);
//        }
//    }
//    catch (Exception) { }
//}

////True if exactly 'count' whole numbers follow the command: "drive 40-40 gives [40, -40]
//static bool Numbers(string[] parts, int count, out int[] numbers)
//{
//    numbers = new int[count];
//    if (parts.Length != count + 1)
//    {
//        return false;
//    }
//    for (int i = 0; i < count; i++)
//    {
//        if (!int.TryParse(parts[i + 1], out numbers[i]))
//        {
//            return false;
//        }
//    }
//    return true;
//}


////Prints one line with every sensor twice a second. The warning comes from the 
////subclasses's own members, so it needs the specific types ,not just Sensor.

////Lab R3: The motors and every sensor, twice a second.
//static async Task DashboardAsync(List<Sensor> sensors, DriveTrain drive, TimeSpan howLong)
//{
//    var end = DateTime.Now + howLong;
//    while (DateTime.Now < end)
//    {
//        string line = string.Join(" | ", sensors.Select(s => $"{s.Name}: {(s.HasReading ? s.Describe() : "-")}"));
//        Console.WriteLine($"  {drive.Describe(),-12}{line}");
//        await Task.Delay(500);
//    }
//}


//Lab R1
//string host = args.Length > 0 ? args[0] : RoverConnection.SimulatorHost;
//await using var rover = new RoverConnection();
//rover.InfoReceived += info => Console.WriteLine($"Hello from {info.Name} ({info.Type}), video at {info.Video}");
//rover.Disconnected += reason => Console.WriteLine($"*** {reason}");

//Console.WriteLine($"Connecting to {host}...");
//try
//{
//    await rover.ConnectAsync(host);
//}
//catch ( Exception ex)
//{
//    Console.WriteLine($"Could not connect: {ex.Message}");
//    return;
//}
//Console.WriteLine($"Connected on port {rover.Port}. Type 'help' for commands.");


//while (true)
//{
//    Console.Write("> ");
//    string[] parts = (Console.ReadLine() ?? "quit").Trim().ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries);
//    if(parts.Length == 0)
//    {
//        continue;
//    }

//    switch (parts[0])
//    {
//        case "help":
//            Console.WriteLine("  info     the rover's hello message");
//            Console.WriteLine("  watch     print the next 10 frames");
//            Console.WriteLine("  stats     frames received and dropped");
//            Console.WriteLine("  lamp on|off     switch the camera's headlight");
//            Console.WriteLine("  tilt  <0-140>     Switch the camera's headlight");
//            Console.WriteLine("  quit");
//            break;

//        case "info":
//            Console.WriteLine(rover.Info is { } i ? $" {i.Name}, {i.Type}, {i.Video}" : " No hello message yet.");
//            break;

//        case "watch":
//            await WatchAsync(rover, 10);
//            break;

//        case "stats":
//            Console.WriteLine($" received {rover.FramesReceived}, dropped {rover.FramesDropped}");
//            break;

//        case "lamp" when parts.Length == 2 && parts[1] is "on" or "off":
//            //Entity 0x04: headlight, 1 = on, 0 = off
//            var lamp = new Frame([0x04, parts[1] == "on" ? (byte)1 : (byte)0]);
//            await rover.SendAsync(lamp);
//            Console.WriteLine($" sent {Frame.ToHex(lamp.ToBytes())}");
//            break;

//        case "tilt" when parts.Length == 2 && int.TryParse(parts[1], out int angle):
//            //Entity 0x03: camera servo angle, 0...140
//            var servo = new Frame([0x03, (byte)Math.Clamp(angle, 0, 140)]);
//            await rover.SendAsync(servo);
//            Console.WriteLine($" sent{Frame.ToHex(servo.ToBytes())}");
//            break;

//        case "quit":
//            return;

//        default:
//            Console.WriteLine(" Unknown command. Type 'help'");
//            break;
//    }

//    //Subscribes tp FrameReceived for a moment, then unsubsribes again.
//    static async Task WatchAsync(RoverConnection rover, int count)
//    {
//        int seen = 0;
//        //RunContinuationsAsynchronously: without it, the code after 'await' would carry on
//        //inside Print, on the receive thread, and block it at the next ReadLine.

//        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

//        void Print(Frame frame)
//        {
//            Console.WriteLine($" {frame}");
//            if(Interlocked.Increment(ref seen) >= count)
//            {
//                done.TrySetResult();
//            }
//        }
//        rover.FrameReceived += Print;
//        await Task.WhenAny(done.Task, Task.Delay(3000));
//        rover.FrameReceived -= Print;
//        if (seen == 0)
//        {
//            Console.WriteLine(" No frames in 3 seconds.");
//        }
//    }
//}


