using System;
using System.Collections.Generic;
using System.Formats.Asn1;
using System.Linq.Expressions;
using System.Text;
using RoverProject.Actuators;
using RoverProject.Sensors;

namespace RoverProject
{
    /// <summary>
    /// One whole rover. It owns the connection, every sensor and every actuator, and a loop 
    /// that sends the actuators' values ten times a second. Callers change the objects; the 
    /// loop makes the real rover match them.
    /// </summary>
    public sealed class Rover : IAsyncDisposable
    {
        ///<summary>How often every actuator's value is sent to the rover.///<summary>
        public static readonly TimeSpan SendInterval = TimeSpan.FromMilliseconds(100);

        ///<summary>The dead-man rule: if Drive is not called again within this time, the rover stops.</summary>
        public static readonly TimeSpan DriveTimeout = TimeSpan.FromMilliseconds(750);

        private readonly RoverConnection _connection = new();
        private readonly TelemetryDecoder _decoder;
        private readonly PoseEstimator? _poseEstimator;
        private readonly object _driveStateLock = new();
        private CancellationTokenSource? _cts;
        private Task? _sendLoop;
        private DateTime _lastDrive = DateTime.MinValue;

        public Rover(RoverCalibration? calibration = null)
        {
            // A rover without measured calibration has no defensible pose estimate.
            _poseEstimator = calibration is null ? null : new PoseEstimator(calibration);
            Sensors = [Distance, IrLeft, IrRight, Battery];
            Actuators = [Motors, Tilt, Headlight, Lights];
            _decoder = new TelemetryDecoder(Sensors);

            //Events up: the connection reports, the rover decodes and passes the news on.
            // += subscribing
            _connection.FrameReceived += frame =>
            {
                _decoder.Decode(frame);
                TelemetryUpdated?.Invoke();
            };
            _connection.InfoReceived += info => InfoReceived?.Invoke(info);
            _connection.Disconnected += reason => Disconnected?.Invoke(reason);
        }
        //----------What a rover Has (composition)-----------
        public UltrasonicSensor Distance { get; } = new();
        public IrObstacleSensor IrLeft { get;  } = new (Side.Left);
        public IrObstacleSensor IrRight { get; } = new(Side.Right);
        public BatteryMonitor Battery { get; } = new();

        /// <summary>
        /// The camera, once connected. It is not started until someone asks for video.
        /// </summary>
        public Camera? Camera { get; private set; }

        public DriveTrain Motors { get; } = new();
        public TiltServo Tilt { get; } = new();
        public Headlight Headlight { get; } = new();
        public LightStrip Lights { get; } = new();
        public IReadOnlyList<Sensor> Sensors { get; }
        public IReadOnlyList<Actuator> Actuators { get; }

        //------ What it knows about its connection------
        public bool IsConnected => _connection.IsConnected;
        public string? Host => _connection.Host;
        public RoverInfo? Info => _connection.Info;
        public int FramesReceived => _connection.FramesReceived;
        public int BadFrames => _connection.FramesDropped + _decoder.BadFrames;
        public RoverPose? EstimatedPose
        {
            get
            {
                lock (_driveStateLock)
                    return _poseEstimator?.Pose;
            }
        }

        ///<summary>Raised after every telemetry frame, once all sensors are updated. Runs on a background thread.</summary>
        public event Action? TelemetryUpdated;
        public event Action<RoverInfo>? InfoReceived;
        public event Action<string>? Disconnected;
        public event Action<RoverPose>? EstimatedPoseUpdated;

        //when await rover.ConnectAsync(host) is called from program.cs, this method runs
        public async Task ConnectAsync(string host, CancellationToken ct = default) 
        {
            if (IsConnected)
            {
                throw new InvalidOperationException("Already connected.");
            }
            await DisconnectAsync(); //tidy up after a connection that was lost
            await _connection.ConnectAsync(host, ct);
            Camera = new Camera(Camera.UrlFor(host));
            _cts = new CancellationTokenSource();
            _sendLoop = SendLoopAsync(_cts.Token);
        }
        ///<summary>
        ///Drive both sides (-100..100) for the next DriveTimeout. Call it again to keep going: 
        ///a driver who stops calling (a crashed UI, a lost network) makes the rover stop.
        ///</summary>
        public void Drive(int left, int right)
        {
            RoverPose? updatedPose;
            lock (_driveStateLock)
            {
                DateTime now = DateTime.UtcNow;
                // Account for the previous motor command before replacing its power values.
                updatedPose = UpdateEstimatedPose(now);
                _lastDrive = now;
                Motors.Drive(left, right);
            }
            if (updatedPose is not null)
                EstimatedPoseUpdated?.Invoke(updatedPose);
        }

        ///<summary>Stop the motors. Never throws, and works whether or not we are connected.</summary>
        public void Stop()
        {
            RoverPose? updatedPose;
            lock (_driveStateLock)
            {
                updatedPose = UpdateEstimatedPose(DateTime.UtcNow);
                _lastDrive = DateTime.MinValue;
                Motors.Stop();
            }
            if (updatedPose is not null)
                EstimatedPoseUpdated?.Invoke(updatedPose);
        }

        private RoverPose? UpdateEstimatedPose(DateTime now)
        {
            if (_poseEstimator is null || _lastDrive == DateTime.MinValue)
                return null;

            TimeSpan duration = now - _lastDrive;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;
            if (duration > DriveTimeout)
                duration = DriveTimeout;

            RoverPose previousPose = _poseEstimator.Pose;
            _poseEstimator.Apply(Motors.Left, Motors.Right, duration);
            RoverPose currentPose = _poseEstimator.Pose;
            return currentPose == previousPose ? null : currentPose;
        }

        //Commands down: every tick, one frame with every actuator's current value.
        private async Task SendLoopAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(SendInterval); // every 100ms
            try
            {
                while(await timer.WaitForNextTickAsync(ct))
                {
                    RoverPose? updatedPose = null;
                    lock (_driveStateLock)
                    {
                        DateTime now = DateTime.UtcNow;
                        if (Motors.IsMoving && _lastDrive != DateTime.MinValue &&
                            now - _lastDrive > DriveTimeout)
                        {
                            // The dead-man timer stops movement at DriveTimeout, not at the next command.
                            updatedPose = UpdateEstimatedPose(_lastDrive + DriveTimeout);
                            _lastDrive = DateTime.MinValue;
                            Motors.Stop();
                        }
                    }
                    if (updatedPose is not null)
                        EstimatedPoseUpdated?.Invoke(updatedPose);
                    //This line takes Actuators = [Motors, Tilt, Headlight, Lights] and creates one frame containing all 4 actuators.
                    await _connection.SendAsync(Actuator.ToFrame([.. Actuators])); 
                }
            }
            catch (OperationCanceledException) { }
            catch(Exception ex)
            {
                Disconnected?.Invoke($"Send failed: {ex.Message}"); 
            }
        }

        //async marks a method as asynchronous, allowing it to use await for non-blocking operations while returning control to the caller
        public async Task DisconnectAsync() 
        {
            if(_cts is null)
            {
                return;
            }

            if(Camera is not null)
            {
                await Camera.StopAsync();
            }
            _cts.Cancel();
            try
            {
                if (_sendLoop is not null)
                {
                    await _sendLoop;
                }

            }
            catch (Exception)
            {

            }

            //Leave the rover stopped: one last frame, sent straight away.
            Stop();
            try
            {
                if (IsConnected)
                {
                    await _connection.SendAsync(Actuator.ToFrame(Motors));
                }
            }
            catch (Exception)
            {

            }
            await _connection.DisconnectAsync();
            _cts.Dispose();
            _cts = null;
        }
        public async ValueTask DisposeAsync()
        {
            await DisconnectAsync();
            await _connection.DisposeAsync();
        }
       
    }
}
