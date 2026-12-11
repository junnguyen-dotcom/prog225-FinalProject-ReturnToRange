using System.Text;

namespace GalaxyRVR.Simulator;

/// <summary>
/// The rover's state as the Arduino sketch (galaxy-rvr v2) sees it, plus a small arena so the
/// sensors respond to driving. Everything here mirrors what the real firmware does, including
/// its quirks; comments name the firmware behaviour each piece copies.
/// </summary>
public sealed class RoverSimulation
{
    // Frame bytes and entity ids, as in galaxy-rvr.ino / onReceive()
    public const byte StartByte = 0xA0, EndByte = 0xA1;
    const byte EntityMotors = 0x01, EntityRgb = 0x02, EntityServo = 0x03, EntityLamp = 0x04, EntityObstacle = 0x05;
    const byte EntityUltrasonic = 0x81, EntityIr = 0x82, EntityBattery = 0x83;

    // Arena, in centimetres. Origin bottom-left, heading 0 = +Y ("north"), clockwise degrees.
    public const double ArenaWidth = 240, ArenaHeight = 180;
    public static readonly (double X, double Y, double W, double H) Box = (150, 110, 40, 30);
    const double RoverRadius = 9, UltrasonicRangeCm = 300, IrRangeCm = 12, IrAngle = 40;
    const double MaxSpeedCmPerSec = 40, MaxTurnDegPerSec = 180;

    readonly SimulatorOptions _options;
    readonly object _lock = new();
    readonly Log _log = new();

    // Arduino-side state
    bool _appState;                      // STATE_APP vs STATE_IDLE (aiCam.ws_connected)
    int _left, _right, _servo = 90;
    byte _r, _g, _b;
    bool _lamp;
    string _mode = "Manual";
    int _obstaclePower = 65;

    // Camera-side state
    int _clients;
    DateTime _lastText = DateTime.UtcNow;

    // World state
    double _x = 60, _y = 60, _heading = 0, _battery = 8.20;
    int _effectiveLeft, _effectiveRight;

    public RoverSimulation(SimulatorOptions options) => _options = options;

    public string Name => _options.Name;

    // ------------------------------------------------------------------ camera events

    public void OnClientConnected(string remote)
    {
        lock (_lock)
        {
            _clients++;
            _lastText = DateTime.UtcNow;
            // Like 1.4.2: the hello message is sent and the Arduino goes straight to APP.
            SetAppState(true, $"[camera] client connected from {remote}");
        }
    }

    public void OnClientDisconnected(string remote)
    {
        lock (_lock)
        {
            _clients = Math.Max(0, _clients - 1);
            if (_clients == 0)
                SetAppState(false, $"[camera] client {remote} disconnected");
        }
    }

    public void OnText(string text)
    {
        lock (_lock)
        {
            _lastText = DateTime.UtcNow;
            if (text == "ping")
            {
                // ws_server.cpp 1.4.2: "ping" is forwarded as [APPSTOP], which the Arduino
                // library treats as the app leaving.
                SetAppState(false, "[camera] got text \"ping\" -> forwards [APPSTOP]; Arduino stops (this is why the client must not send \"ping\")");
                return;
            }
            // Any other text is forwarded as a WS+ line, which marks the app as connected.
            if (_options.Verbose)
                _log.Write($"text  {Truncate(text, 60)}");
            SetAppState(true, null);
        }
    }

    /// <summary>Handles one binary WebSocket message. Returns a reason when the frame is rejected.</summary>
    public string? OnBinary(ReadOnlySpan<byte> frame)
    {
        var error = Validate(frame);
        if (error is not null)
        {
            _log.Write($"frame rejected: {error}   bytes: {Hex(frame)}", ConsoleColor.Red);
            return error;
        }

        var payload = frame.Slice(3, frame[1]);
        lock (_lock)
        {
            if (_options.Verbose)
                _log.Write($"frame {Hex(frame)}");
            // Any binary frame sets aiCam.ws_connected = true, so the loop switches back to APP.
            SetAppState(true, null);
            Apply(payload.ToArray());
        }
        return null;
    }

    /// <summary>The checks the Arduino library makes in readInto() before calling onReceive().</summary>
    static string? Validate(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
            return $"too short ({frame.Length} bytes; a frame is at least 4)";
        if (frame[0] != StartByte)
            return $"first byte is 0x{frame[0]:X2}, expected start byte 0xA0";
        int length = frame[1];
        if (frame.Length != length + 4)
            return $"length byte says {length} payload bytes, so the frame should be {length + 4} bytes, but it is {frame.Length}";
        if (frame[^1] != EndByte)
            return $"last byte is 0x{frame[^1]:X2}, expected end byte 0xA1";
        byte checksum = 0;
        foreach (var b in frame.Slice(3, length))
            checksum ^= b;
        if (checksum != frame[2])
            return $"checksum byte is 0x{frame[2]:X2}, but XOR of the payload is 0x{checksum:X2}";
        return null;
    }

    void Apply(byte[] payload)
    {
        // Same walk as onReceive(): entity id, then a fixed number of value bytes.
        for (int i = 0; i < payload.Length; i++)
        {
            byte Next() => ++i < payload.Length ? payload[i] : (byte)0;
            switch (payload[i])
            {
                case EntityMotors:
                {
                    int left = (sbyte)Next(), right = (sbyte)Next();
                    if (_mode != "Manual")
                        _log.Write("mode -> Manual (a motor frame switches the firmware to app control)");
                    _mode = "Manual";
                    SetMotors(left, right);
                    break;
                }
                case EntityRgb:
                {
                    var (r, g, b) = (Next(), Next(), Next());
                    if ((r, g, b) != (_r, _g, _b))
                        _log.Write($"LEDs #{r:X2}{g:X2}{b:X2}");
                    (_r, _g, _b) = (r, g, b);
                    break;
                }
                case EntityServo:
                {
                    int angle = Math.Clamp((int)Next(), 0, 140);
                    if (angle != _servo)
                        _log.Write($"camera tilt {angle} deg");
                    _servo = angle;
                    break;
                }
                case EntityLamp:
                {
                    bool on = Next() == 1;
                    if (on != _lamp)
                        _log.Write($"headlight {(on ? "on" : "off")}");
                    _lamp = on;
                    break;
                }
                case EntityObstacle:
                {
                    var (enabled, mode, power) = (Next(), Next(), Next());
                    var newMode = enabled == 0 ? "Manual" : mode == 0 ? "Avoid" : "Follow";
                    if (newMode != _mode || power != _obstaclePower)
                        _log.Write($"mode -> {newMode}{(enabled != 0 ? $" at {power}% power" : "")}");
                    _mode = newMode;
                    _obstaclePower = power;
                    if (enabled == 0)
                        SetMotors(0, 0);
                    break;
                }
                default:
                    _log.Write($"unknown entity id 0x{payload[i]:X2} at payload byte {i}; the rest of this frame is ignored", ConsoleColor.Yellow);
                    return;
            }
        }
    }

    DateTime _lastMotorLog;

    void SetMotors(int left, int right)
    {
        left = Math.Clamp(left, -100, 100);
        right = Math.Clamp(right, -100, 100);
        bool changed = (left, right) != (_left, _right);
        (_left, _right) = (left, right);
        // A joystick changes the values constantly: log at most 5 times a second, but always log a stop.
        if (changed && (left == 0 && right == 0 || DateTime.UtcNow - _lastMotorLog > TimeSpan.FromMilliseconds(200)))
        {
            _log.Write($"motors L {left,4} R {right,4}");
            _lastMotorLog = DateTime.UtcNow;
        }
    }

    void SetAppState(bool app, string? reason)
    {
        if (reason is not null)
            _log.Write(reason, app ? ConsoleColor.Green : ConsoleColor.Yellow);
        if (app == _appState)
            return;
        _appState = app;
        if (app)
        {
            _log.Write("Arduino: State changed to APP", ConsoleColor.Green);
        }
        else
        {
            // galaxy-rvr.ino, case STATE_IDLE: carStop(); servoAngle = 90;
            _log.Write("Arduino: State changed to IDLE (motors stopped, camera tilt reset to 90)", ConsoleColor.Yellow);
            _left = _right = 0;
            _servo = 90;
            _mode = "Manual";
        }
    }

    /// <summary>Moves the rover by hand (like picking it up), regardless of the motors.</summary>
    public void Nudge(double forwardCm, double turnDeg)
    {
        lock (_lock)
        {
            _heading = (_heading + turnDeg + 360) % 360;
            double rad = _heading * Math.PI / 180;
            double nx = _x + Math.Sin(rad) * forwardCm, ny = _y + Math.Cos(rad) * forwardCm;
            if (!Blocked(nx, ny, RoverRadius))
                (_x, _y) = (nx, ny);
        }
    }

    // ------------------------------------------------------------------ simulation loop

    public async Task RunAsync(CancellationToken ct)
    {
        const double dt = 0.05;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(dt));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                lock (_lock)
                {
                    CheckKeepAlive();
                    Step(dt);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    void CheckKeepAlive()
    {
        if (_clients == 0 || _options.KeepAliveTimeout <= TimeSpan.Zero)
            return;
        if (DateTime.UtcNow - _lastText <= _options.KeepAliveTimeout)
            return;
        // ws_server.cpp 1.4.2 checkPingPong(): resets its timer and prints "[DISCONNECTED] timeout"
        // to the Arduino, every TIMEOUT ms, for as long as no text arrives. The socket stays open.
        _lastText = DateTime.UtcNow;
        SetAppState(false, $"[camera] no TEXT message for {_options.KeepAliveTimeout.TotalSeconds:0.#} s -> tells the Arduino \"[DISCONNECTED] timeout\" (binary frames don't count on firmware 1.4.2)");
    }

    void Step(double dt)
    {
        var (left, right) = _appState ? Drive() : (0, 0);
        // The firmware maps 1..100 to PWM 28..255; below roughly 10% the gearmotors stall.
        _effectiveLeft = Math.Abs(left) < 10 ? 0 : left;
        _effectiveRight = Math.Abs(right) < 10 ? 0 : right;

        double forward = (_effectiveLeft + _effectiveRight) / 200.0 * MaxSpeedCmPerSec * dt;
        double turn = (_effectiveLeft - _effectiveRight) / 200.0 * MaxTurnDegPerSec * dt;
        _heading = (_heading + turn + 360) % 360;
        double rad = _heading * Math.PI / 180;
        double nx = _x + Math.Sin(rad) * forward, ny = _y + Math.Cos(rad) * forward;
        if (!Blocked(nx, ny, RoverRadius))
            (_x, _y) = (nx, ny);

        double load = (Math.Abs(_effectiveLeft) + Math.Abs(_effectiveRight)) / 200.0;
        _battery = Math.Max(6.8, _battery - (0.00002 + load * 0.0004) * dt);
    }

    /// <summary>Motor powers for the current mode, like modeHandler() in the sketch.</summary>
    (int Left, int Right) Drive()
    {
        switch (_mode)
        {
            case "Avoid":
            {
                var (distance, irLeft, irRight) = Sense();
                int p = _obstaclePower;
                if (irLeft && irRight || distance is < 20)
                    return (-p, p);               // turn left in place
                if (irLeft) return (p, -p / 2);   // veer right
                if (irRight) return (-p / 2, p);  // veer left
                return (p, p);
            }
            case "Follow":
            {
                var (distance, irLeft, irRight) = Sense();
                int p = _obstaclePower;
                if (distance is < 6) return (0, 0);
                if (distance is < 40) return (p, p);
                if (irLeft) return (-p, p);
                if (irRight) return (p, -p);
                return (0, 0);
            }
            default:
                return (_left, _right);
        }
    }

    (double? DistanceCm, bool IrLeft, bool IrRight) Sense()
    {
        double? distance = Ray(_heading, UltrasonicRangeCm);
        bool irLeft = Ray(_heading - IrAngle, IrRangeCm) is not null;
        bool irRight = Ray(_heading + IrAngle, IrRangeCm) is not null;
        return (distance, irLeft, irRight);
    }

    /// <summary>Distance from the rover's nose to the first obstacle along a heading, or null if none in range.</summary>
    double? Ray(double headingDeg, double range)
    {
        double rad = headingDeg * Math.PI / 180;
        double dx = Math.Sin(rad), dy = Math.Cos(rad);
        for (double d = 0; d <= range; d += 0.5)
        {
            double px = _x + dx * (RoverRadius + d), py = _y + dy * (RoverRadius + d);
            if (Blocked(px, py, 0))
                return d;
        }
        return null;
    }

    static bool Blocked(double x, double y, double radius) =>
        x - radius < 0 || y - radius < 0 || x + radius > ArenaWidth || y + radius > ArenaHeight
        || x + radius > Box.X && x - radius < Box.X + Box.W && y + radius > Box.Y && y - radius < Box.Y + Box.H;

    // ------------------------------------------------------------------ outputs

    /// <summary>True while the Arduino is in STATE_APP; handleSensorData() only sends telemetry then.</summary>
    public bool SendsTelemetry
    {
        get { lock (_lock) return _appState; }
    }

    /// <summary>A telemetry frame laid out like the sketch's handleSensorData().</summary>
    public byte[] TelemetryFrame()
    {
        lock (_lock)
        {
            var (distance, irLeft, irRight) = Sense();
            // ultrasonicRead() returns -1 when out of range; the sketch sends value * 10 as uint16.
            int mm = distance is { } cm ? (int)Math.Round(Math.Max(2, cm) * 10) : unchecked((ushort)-10);
            var payload = new byte[]
            {
                EntityUltrasonic, (byte)(mm >> 8), (byte)mm,
                EntityIr, (byte)((irLeft ? 0b10 : 0) | (irRight ? 0b01 : 0)),
                EntityBattery, (byte)Math.Clamp(Math.Round((_battery - 6) * 100), 0, 255),
            };
            var frame = new byte[payload.Length + 4];
            frame[0] = StartByte;
            frame[1] = (byte)payload.Length;
            payload.CopyTo(frame, 3);
            frame[^1] = EndByte;
            // The sketch's checksum covers start + length + payload (unlike the app -> rover direction).
            byte checksum = 0;
            for (int i = 0; i < frame.Length - 1; i++)
                if (i != 2) checksum ^= frame[i];
            frame[2] = checksum;
            return frame;
        }
    }

    public string HelloJson(string videoUrl) =>
        $"{{\"Name\":\"{_options.Name}\",\"Type\":\"GalaxyRVR\",\"Check\":\"SC\",\"video\":\"{videoUrl}\"}}";

    public Snapshot Read()
    {
        lock (_lock)
        {
            var (distance, irLeft, irRight) = Sense();
            return new Snapshot(_x, _y, _heading, _appState, _clients, _left, _right, _effectiveLeft, _effectiveRight,
                _servo, _r, _g, _b, _lamp, _mode, distance, irLeft, irRight, _battery);
        }
    }

    public sealed record Snapshot(
        double X, double Y, double Heading, bool AppState, int Clients,
        int Left, int Right, int EffectiveLeft, int EffectiveRight,
        int Servo, byte R, byte G, byte B, bool Lamp, string Mode,
        double? DistanceCm, bool IrLeft, bool IrRight, double Battery);

    static string Hex(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
            sb.Append($"{b:X2} ");
        return sb.ToString().TrimEnd();
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    sealed class Log
    {
        readonly object _console = new();

        public void Write(string message, ConsoleColor? color = null)
        {
            lock (_console)
            {
                Console.Write($"{DateTime.Now:HH:mm:ss.fff}  ");
                if (color is { } c) Console.ForegroundColor = c;
                Console.WriteLine(message);
                Console.ResetColor();
            }
        }
    }
}
