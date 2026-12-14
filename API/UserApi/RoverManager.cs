using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RoverProject;
using RoverProject.Actuators;
using RoverProject.Sensors;
using UserApi.Api;

namespace UserApi
{
    // Coordinates the configured rovers for the API: driving, estimated routes,
    // return-to-home, safety checks, and the logs that record those operations.
    public sealed class RoverManager : IAsyncDisposable
    {
        public enum DriveFailure { None, RoverNotFound, Disconnected, ControlledByAnotherUser }
        public enum StopFailure { None, RoverNotFound, Disconnected }
        public enum RouteFailure { None, RoverNotFound, Disconnected, Uncalibrated, Disabled, Busy, NotDriver, NoTrail, UnsafeSensors, InvalidSettings }
        //Describe why drive,stop or route operations failed.

        // A single return has a 120-second deadline, including any shortcut attempt.
        private static readonly TimeSpan MaxReturnTime = TimeSpan.FromSeconds(120);

        public sealed record PoseStatus(RoverPose Pose, RoverPose Home, double DistanceFromHomeCm);
        //Estimate current pose, home pose, distance between them
        
        public sealed record ReturnSettings(double? QuietTimeSeconds, int ReturnPower, double HomeRadiusCm,
            bool Enabled, bool ManualEnabled);
        //Group the current return settings. double? means QuietTimeSeconds may be null; that's used when automatic return is disabled.
        
        public sealed record ReturnSettingsUpdate(double QuietTimeSeconds, int ReturnPower, double HomeRadiusCm);
        //Holds new settings supplied to the API

        //Map rover IDs to rover objects and host addresses.
        //Comparer means IDs are treated case-insensitively
        private readonly Dictionary<string, Rover> _rovers = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _hosts = new(StringComparer.OrdinalIgnoreCase);
        //Store each rover's network address by ID.

        // Protects ownership changes when multiple API requests arrive together.
        private readonly object _driveLock = new();

        // Stores the current driver's identity and most recent command time per rover.
        private readonly Dictionary<string, DriveOwner> _driveOwners =
            new(StringComparer.OrdinalIgnoreCase);

        //Stores the return/ watchdog state for each rover.
        private readonly Dictionary<string, RoverWatchdogState> _watchdogs =
            new(StringComparer.OrdinalIgnoreCase);

        // Records who currently controls a rover and when they last sent a drive command.
        private sealed class DriveOwner
        {
            public string UserId { get; init; } = "";
            public DateTime LastCommandUtc { get; set; }
        }

        // Each rover gets its own settings, route, and return-task state. A null
        // ReturnAfter disables automatic return; manual return is configured separately.
        private sealed class RoverWatchdogState
        {
            public TimeSpan? ReturnAfter { get; set; }
            // Manual return can be enabled without starting the automatic watchdog.
            public bool ManualReturnEnabled { get; init; }
            public int ReturnPower { get; set; } = 20;
            public double HomeRadiusCm { get; set; } = 2;
            // Requirement 4: opt in to the simulator-first shortcut rather than enabling it on every rover.
            public bool ShortcutEnabled { get; init; }
            public DateTime? LastDriverCommandUtc { get; set; }
            // Requirement 6: retain the last driver even when the ordinary drive lock is released.
            public string? LastDriverUserId { get; set; }       //Store the last driver's command time and identity
            public RoverPose? Home { get; set; }                //The saved estimated home pose.
            public List<RoverPose> Trail { get; } = new();      //The active trail used for navigation
            // The navigation route can be shortened or rebased; this list keeps every pose since home.
            public List<RoverPose> RecordedTrail { get; } = new();     //Keeps recorded poses since home separately from the active navigation trail
            // Extension: count outbound distance separately for each rover.
            public BreadcrumbDistanceTracker BreadcrumbDistance { get; } = new();
            public bool ReturnAttempted { get; set; } // Prevent repeated watchdog attempts until re-armed.
            public bool IsReturning { get; set; }     // True while return control is active.
            public CancellationTokenSource? ReturnCancellation { get; set; } // Interrupts the current return.
            public Task? ReturnTask { get; set; }      // Tracks the asynchronous return, including cleanup.
            public ReturnAttempt? CurrentReturn { get; set; } // Outcome and distance for the active attempt.
        }

        // Keep each return's identity, starting driver, reason, estimated travel,
        // and eventual outcome separate from later driver commands.
        private sealed class ReturnAttempt
        {
            public Guid Id { get; } = Guid.NewGuid();
            public string? Driver { get; init; }
            public string Reason { get; init; } = "";
            public RoverPose? LastPose { get; set; }
            public double DistanceCm { get; set; }
            public string? Outcome { get; set; }
            public string? Detail { get; set; }
        }

        // These services persist commands, poses, return outcomes, and camera breadcrumbs.
        // The camera hub shares the camera reader rather than opening a separate stream.
        private readonly DriveLog _driveLog;
        private readonly PoseTrailLog _poseTrail;
        private readonly ReturnHistoryLog _returnHistory;
        private readonly BreadcrumbStore _breadcrumbs;
        private readonly CameraStreamHub _cameraHub;
        private readonly ILogger<RoverManager> _logger;
        private readonly CancellationTokenSource _watchdogCancellation = new();
        private readonly Task _watchdogTask;

        // The loop checks frequently, but the pose and sensor readings remain estimates.
        private static readonly TimeSpan WatchdogCheckInterval = TimeSpan.FromMilliseconds(100);
        private const double WaypointToleranceCm = 2;
        private const double HeadingToleranceDegrees = 12;
        // Requirement 4: keep a conservative buffer and reject old sensor readings.
        private const double ReturnClearanceCm = 15;
        private static readonly TimeSpan SensorMaxAge = TimeSpan.FromSeconds(1);

        public RoverManager(
            IConfiguration configuration,
            DriveLog driveLog,
            PoseTrailLog poseTrail,
            ReturnHistoryLog returnHistory,
            BreadcrumbStore breadcrumbs,
            CameraStreamHub cameraHub,
            ILogger<RoverManager> logger)
        {
            _driveLog = driveLog;
            _poseTrail = poseTrail;
            _returnHistory = returnHistory;
            _breadcrumbs = breadcrumbs;
            _cameraHub = cameraHub;
            _logger = logger;
            // Build one Rover and one watchdog state per configured ID. Invalid
            // configuration fails startup rather than enabling unsafe estimates.
            foreach (IConfigurationSection section in
                     configuration.GetSection("Rovers").GetChildren())
            {
                string? id = section["Id"];
                string? host = section["Host"];

                if (string.IsNullOrWhiteSpace(id) ||
                    string.IsNullOrWhiteSpace(host))
                {
                    throw new InvalidOperationException(
                        "Each configured rover must have an Id and Host.");
                }

                if (_rovers.ContainsKey(id))
                {
                    throw new InvalidOperationException(
                        $"Duplicate rover ID: {id}");
                }

                // Calibration lets the rover estimate its pose from motor movement.
                // Returns require it even when only manual return is enabled.
                RoverCalibration? calibration = ReadCalibration(section, id);
                TimeSpan? returnAfter = ReadReturnAfter(section, id);
                // Preserve manual-return behavior for existing watchdog-enabled configurations.
                bool manualReturnEnabled = section.GetValue<bool?>("Watchdog:ManualReturnEnabled")
                    ?? (returnAfter is not null);
                if ((returnAfter is not null || manualReturnEnabled) && calibration is null)
                {
                    throw new InvalidOperationException(
                        $"Rover '{id}' needs calibration to enable a return.");
                }

                Rover rover = new(calibration);
                // Record connection failures so hardware disconnects can be diagnosed.
                rover.Disconnected += reason =>
                    _logger.LogWarning("Rover {RoverId} disconnected: {Reason}", id, reason);

                int returnPower = section.GetValue<int?>("Watchdog:ReturnPower") ?? 20;
                double homeRadius = section.GetValue<double?>("Watchdog:HomeRadiusCm") ?? 2;
                if (returnPower < DriveTrain.StallPower || returnPower > DriveTrain.MaxPower ||
                    !double.IsFinite(homeRadius) || homeRadius <= 0)
                    throw new InvalidOperationException(
                        $"Rover '{id}' has an invalid Watchdog:ReturnPower or HomeRadiusCm.");

                RoverWatchdogState watchdog = new()
                {
                    ReturnAfter = returnAfter,
                    ManualReturnEnabled = manualReturnEnabled,
                    ShortcutEnabled = section.GetValue<bool>("Watchdog:ShortcutEnabled"),
                    ReturnPower = returnPower,        
                    HomeRadiusCm = homeRadius         
                };
                _rovers.Add(id, rover);
                _hosts.Add(id, host);
                _watchdogs.Add(id, watchdog);

                // Save the estimator's initial relative origin as this run's home point.
                if (rover.EstimatedPose is { } homePose)
                {
                    watchdog.Home = homePose;
                    watchdog.Trail.Add(homePose);
                    watchdog.RecordedTrail.Add(homePose);
                    watchdog.BreadcrumbDistance.Reset(homePose);
                    _poseTrail.Append(id, homePose, isHome: true);
                }
                rover.EstimatedPoseUpdated += pose => RecordPose(id, rover, watchdog, pose);

                // Requirement 5: react to each new front-sensor reading during an automatic return.
                rover.Distance.Changed += sensor => StopReturnForObstacle(id, rover, watchdog, sensor);
                rover.IrLeft.Changed += sensor => StopReturnForObstacle(id, rover, watchdog, sensor);
                rover.IrRight.Changed += sensor => StopReturnForObstacle(id, rover, watchdog, sensor);
            }

            if (_rovers.Count == 0)
            {
                throw new InvalidOperationException(
                    "No rovers are configured in appsettings.json.");
            }

            // One background loop watches all configured rovers until disposal.
            _watchdogTask = Task.Run(() => WatchdogLoopAsync(_watchdogCancellation.Token));
        }

        // Expose the configured IDs without exposing the rover dictionary itself.
        public IReadOnlyCollection<string> RoverIds => _rovers.Keys;

        // Calibration is optional as a whole, but all three values are required
        // together. RoverCalibration validates the actual numeric ranges.
        private static RoverCalibration? ReadCalibration(IConfigurationSection roverSection, string roverId)
        {
            IConfigurationSection calibration = roverSection.GetSection("Calibration");
            double? leftSpeed = calibration.GetValue<double?>("LeftSpeedCmPerSecondAt100");
            double? rightSpeed = calibration.GetValue<double?>("RightSpeedCmPerSecondAt100");
            double? trackWidth = calibration.GetValue<double?>("TrackWidthCm");

            // Allow an uncalibrated rover, but reject partial settings instead of silently estimating.
            if (leftSpeed is null && rightSpeed is null && trackWidth is null)
                return null;
            if (leftSpeed is null || rightSpeed is null || trackWidth is null)
                throw new InvalidOperationException(
                    $"Rover '{roverId}' calibration must include both side speeds and track width.");

            try
            {
                return new RoverCalibration(leftSpeed.Value, rightSpeed.Value, trackWidth.Value);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new InvalidOperationException(
                    $"Rover '{roverId}' calibration values must be finite positive numbers.", ex);
            }
        }

        // Convert the configured quiet period to a duration; no value means the
        // watchdog will not start returns automatically for this rover.
        private static TimeSpan? ReadReturnAfter(IConfigurationSection roverSection, string roverId)
        {
            double? seconds = roverSection.GetSection("Watchdog")
                .GetValue<double?>("ReturnAfterSeconds");
            if (seconds is null)
                return null;
            if (!double.IsFinite(seconds.Value) || seconds.Value <= 0 ||
                seconds.Value > TimeSpan.MaxValue.TotalSeconds)
            {
                throw new InvalidOperationException(
                    $"Rover '{roverId}' Watchdog:ReturnAfterSeconds must be a finite positive number.");
            }

            return TimeSpan.FromSeconds(seconds.Value);
        }

        // Called when the rover updates its estimated pose. Keep the full
        // recorded history separate from the route that a return will follow.
        private void RecordPose(string roverId, Rover rover, RoverWatchdogState watchdog, RoverPose pose)
        {
            lock (_driveLock)
            {
                watchdog.RecordedTrail.Add(pose);
                // Keep the active route to driver-created points; return motion is logged but not added to it.
                if (!watchdog.IsReturning)
                {
                    watchdog.Trail.Add(pose);
                    // Extension: capture at each estimated outbound metre without writing files on this thread.
                    long crossings = watchdog.BreadcrumbDistance.Observe(pose);
                    if (crossings > 0)
                        _breadcrumbs.Capture(roverId, rover.Camera, pose, watchdog.BreadcrumbDistance.DistanceCm, crossings);
                }
                else
                {
                    watchdog.BreadcrumbDistance.ObserveReturn(pose);
                    // Track estimated return travel separately from the outbound breadcrumb distance.
                    if (watchdog.CurrentReturn is { } attempt)
                    {
                        if (attempt.LastPose is { } previous)
                            attempt.DistanceCm += DistanceBetween(previous, pose);
                        attempt.LastPose = pose;
                    }
                }
                _poseTrail.Append(roverId, pose);
            }
        }

        // Sensor events can interrupt a return immediately; this complements
        // the freshness and clearance checks before each forward command.
        private void StopReturnForObstacle(string roverId, Rover rover, RoverWatchdogState watchdog, Sensor sensor)
        {
            bool obstacle = sensor switch
            {
                UltrasonicSensor ultrasonic => ultrasonic.IsCloserThan(ReturnClearanceCm),
                IrObstacleSensor infrared => infrared.ObstacleDetected,
                _ => false
            };
            if (!obstacle)
                return;

            lock (_driveLock)
            {
                if (!watchdog.IsReturning)
                    return;

                // Requirement 5: cancel the return before stopping so it cannot issue another drive command.
                // Requirement 7: preserve the sensor reason before cancellation reaches the return task.
                if (watchdog.CurrentReturn is { } attempt && attempt.Outcome is null)
                {
                    attempt.Outcome = "obstacle";
                    attempt.Detail = sensor.Name;
                }
                watchdog.ReturnCancellation?.Cancel();
                watchdog.ReturnAttempted = true;
                rover.Stop();
                if (rover.EstimatedPose is { } currentPose)
                    RebaseTrailAtCurrentPose(watchdog, currentPose);
                watchdog.IsReturning = false;
                _logger.LogWarning(
                    "Requirement 5: rover {RoverId} stopped its return after an obstacle was detected by {Sensor}.",
                    roverId, sensor.Name);
            }
        }

        // TryGetValue returns false for an unknown ID instead of throwing.
        public bool TryGetRover(string id, out Rover? rover)
        {
            return _rovers.TryGetValue(id, out rover);
        }

        // Return a consistent snapshot without changing the estimator's original coordinates.
        public RouteFailure GetPose(string id, out PoseStatus? status)
        {
            status = null;
            lock (_driveLock)
            {
                if (!_rovers.TryGetValue(id, out Rover? rover))
                    return RouteFailure.RoverNotFound;
                if (rover.EstimatedPose is not { } pose || _watchdogs[id].Home is not { } home)
                    return RouteFailure.Uncalibrated;
                status = new PoseStatus(pose, home, DistanceBetween(pose, home));
                return RouteFailure.None;
            }
        }

        // Copy the full recorded trail while locked so callers cannot modify it.
        public RouteFailure GetTrail(string id, out IReadOnlyList<RoverPose>? trail)
        {
            trail = null;
            lock (_driveLock)
            {
                if (!_watchdogs.TryGetValue(id, out RoverWatchdogState? watchdog))
                    return RouteFailure.RoverNotFound;
                if (watchdog.Home is null)
                    return RouteFailure.Uncalibrated;
                trail = watchdog.RecordedTrail.ToArray();
                return RouteFailure.None;
            }
        }

        // Home is a pose in the existing coordinate system, not a reset of the estimator.
        public RouteFailure SetHome(string id, out PoseStatus? status)
        {
            status = null;
            lock (_driveLock)
            {
                if (!_rovers.TryGetValue(id, out Rover? rover))
                    return RouteFailure.RoverNotFound;
                if (!rover.IsConnected)
                    return RouteFailure.Disconnected;
                RoverWatchdogState watchdog = _watchdogs[id];
                if (watchdog.IsReturning || watchdog.ReturnTask is { IsCompleted: false } || rover.Motors.IsMoving)
                    return RouteFailure.Busy;
                if (rover.EstimatedPose is not { } pose)
                    return RouteFailure.Uncalibrated;

                // Save the home marker before changing memory so storage errors do not claim success.
                _poseTrail.Append(id, pose, isHome: true);
                watchdog.Home = pose;
                watchdog.Trail.Clear();
                watchdog.Trail.Add(pose);
                watchdog.RecordedTrail.Clear();
                watchdog.RecordedTrail.Add(pose);
                watchdog.BreadcrumbDistance.Reset(pose);
                watchdog.LastDriverCommandUtc = null;
                watchdog.LastDriverUserId = null;
                watchdog.ReturnAttempted = false;
                _driveOwners.Remove(id);
                status = new PoseStatus(pose, pose, 0);
                return RouteFailure.None;
            }
        }

        // Return a snapshot of the current in-memory settings, including
        // whether automatic and manual return are enabled.
        public RouteFailure GetReturnSettings(string id, out ReturnSettings? settings)
        {
            settings = null;
            lock (_driveLock)
            {
                if (!_watchdogs.TryGetValue(id, out RoverWatchdogState? watchdog))
                    return RouteFailure.RoverNotFound;
                settings = new ReturnSettings(watchdog.ReturnAfter?.TotalSeconds,
                    watchdog.ReturnPower, watchdog.HomeRadiusCm, watchdog.ReturnAfter is not null,
                    watchdog.ManualReturnEnabled);
                return RouteFailure.None;
            }
        }

        // Settings change only this running API; they cannot enable a disabled physical rover.
        public RouteFailure UpdateReturnSettings(string id, ReturnSettingsUpdate update, out ReturnSettings? settings)
        {
            settings = null;
            if (!double.IsFinite(update.QuietTimeSeconds) || update.QuietTimeSeconds <= 0 ||
                update.ReturnPower < DriveTrain.StallPower || update.ReturnPower > DriveTrain.MaxPower ||
                !double.IsFinite(update.HomeRadiusCm) || update.HomeRadiusCm <= 0)
                return RouteFailure.InvalidSettings;

            // Validate conversion separately: even a finite double can exceed TimeSpan's range.
            TimeSpan quietTime;
            try
            {
                quietTime = TimeSpan.FromSeconds(update.QuietTimeSeconds);
            }
            catch (OverflowException)
            {
                return RouteFailure.InvalidSettings;
            }
            if (quietTime <= TimeSpan.Zero)
                return RouteFailure.InvalidSettings;

            lock (_driveLock)
            {
                if (!_watchdogs.TryGetValue(id, out RoverWatchdogState? watchdog))
                    return RouteFailure.RoverNotFound;
                if (watchdog.ReturnAfter is null)
                    return RouteFailure.Disabled;
                if (watchdog.IsReturning || watchdog.ReturnTask is { IsCompleted: false })
                    return RouteFailure.Busy;
                watchdog.ReturnAfter = quietTime;
                watchdog.ReturnPower = update.ReturnPower;
                watchdog.HomeRadiusCm = update.HomeRadiusCm;
                settings = new ReturnSettings(quietTime.TotalSeconds, update.ReturnPower, update.HomeRadiusCm,
                    true, watchdog.ManualReturnEnabled);
                return RouteFailure.None;
            }
        }

        // A manual return belongs to the last driver or an admin and uses the same safety checks as the watchdog.
        public RouteFailure StartManualReturn(string id, string userId, bool isAdmin, out Guid? returnId)
        {
            returnId = null;
            lock (_driveLock)
            {
                if (!_rovers.TryGetValue(id, out Rover? rover))
                    return RouteFailure.RoverNotFound;
                RoverWatchdogState watchdog = _watchdogs[id];
                if (!isAdmin && !string.Equals(watchdog.LastDriverUserId, userId, StringComparison.Ordinal))
                    return RouteFailure.NotDriver;
                if (!watchdog.ManualReturnEnabled)
                    return RouteFailure.Disabled;
                if (!rover.IsConnected)
                    return RouteFailure.Disconnected;
                if (rover.EstimatedPose is null || watchdog.Home is null)
                    return RouteFailure.Uncalibrated;
                if (watchdog.IsReturning || watchdog.ReturnTask is { IsCompleted: false })
                    return RouteFailure.Busy;

                // Stop the previous command and record its final estimated pose before planning.
                // The route must have somewhere to go, and the front readings must be safe.
                rover.Stop();
                if (rover.EstimatedPose is not { } currentPose)
                    return RouteFailure.Uncalibrated;
                if (watchdog.Trail.Count <= 1 ||
                    DistanceBetween(currentPose, watchdog.Home) <= watchdog.HomeRadiusCm)
                    return RouteFailure.NoTrail;
                if (!HasClearReadings(rover, DateTime.MinValue, ReturnClearanceCm))
                    return RouteFailure.UnsafeSensors;

                returnId = StartReturnLocked(id, rover, watchdog, "manual", _watchdogCancellation.Token);
                return RouteFailure.None;
            }
        }

        // Keep the existing boolean API for callers that don't need the failure reason.
        public bool TryDrive(string id, string userId, int left, int right, bool isAdmin)
            => TryDrive(id, userId, left, right, isAdmin, out _);

        // Explain why a command was rejected without reporting a disconnected rover as busy.
        public bool TryDrive(string id, string userId, int left, int right, bool isAdmin, out DriveFailure failure)
        {
            failure = DriveFailure.None;
            if (!TryGetRover(id, out Rover? rover) || rover is null)
            {
                failure = DriveFailure.RoverNotFound;
                return false;
            }

            lock (_driveLock)
            {
                // Do not start motors, claim ownership, or log a drive when the connection is closed.
                if (!rover.IsConnected)
                {
                    failure = DriveFailure.Disconnected;
                    return false;
                }

                DateTime now = DateTime.UtcNow;
                RoverWatchdogState watchdog = _watchdogs[id];

                // Requirement 6: only the original driver or an admin may interrupt a return.
                if (watchdog.IsReturning &&
                    !isAdmin &&
                    !string.Equals(watchdog.LastDriverUserId, userId, StringComparison.Ordinal))
                {
                    failure = DriveFailure.ControlledByAnotherUser;
                    return false;
                }

                // Outside a return, keep the existing short manual-control window.
                if (!watchdog.IsReturning &&
                    _driveOwners.TryGetValue(id, out DriveOwner? owner) &&
                    !string.Equals(owner.UserId, userId, StringComparison.Ordinal) &&
                    now - owner.LastCommandUtc < Rover.DriveTimeout)
                {
                    failure = DriveFailure.ControlledByAnotherUser;
                    return false;
                }

                // Cancel before issuing manual movement, then keep the remaining
                // route usable if control was taken over partway home.
                bool wasReturning = watchdog.IsReturning;
                CancelReturn(watchdog, "taken_over", userId);

                // Log the command, send it to the rover, then record who owns control.
                _driveLog.Append("drive", id, userId, left, right);
                try
                {
                    rover.Drive(left, right);
                }
                finally
                {
                    watchdog.IsReturning = false;
                }

                if (wasReturning)
                {
                    // Preserve the remaining homeward route if a driver takes over mid-return.
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }

                // This new command both owns the short drive window and re-arms
                // the watchdog's quiet-time countdown for this driver.
                DateTime commandTime = DateTime.UtcNow;
                watchdog.LastDriverCommandUtc = commandTime;
                watchdog.LastDriverUserId = userId;
                _driveOwners[id] = new DriveOwner
                {
                    UserId = userId,
                    LastCommandUtc = commandTime
                };

                // Extension: share the existing camera reader; a camera problem must not undo the drive command.
                if (rover.EstimatedPose is not null && rover.Camera is { } camera)
                {
                    try
                    {
                        _cameraHub.EnsureStarted(camera);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _logger.LogWarning(ex, "Could not start breadcrumb camera for rover {RoverId}.", id);
                    }
                }
                return true;
            }
        
        }

        // Stop the rover and release its driver lock.
        // The API route controls who is allowed to call this method.
        public bool StopAndRelease(string id, string userId)
            => StopAndRelease(id, userId, out _);

        public bool StopAndRelease(string id, string userId, out StopFailure failure)
        {
            failure = StopFailure.None;
            if (!TryGetRover(id, out Rover? rover) || rover is null)
            {
                failure = StopFailure.RoverNotFound;
                return false;
            }

            lock (_driveLock)
            {
                bool wasConnected = rover.IsConnected;
                RoverWatchdogState watchdog = _watchdogs[id];
                bool wasReturning = watchdog.IsReturning;
                bool returnWasAttempted = watchdog.ReturnAttempted;
                CancelReturn(watchdog, "stopped", userId);
                rover.Stop();
                watchdog.IsReturning = false;
                if (wasReturning)
                {
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }
                // Requirement 5: a stop cancels this return until a new drive command re-arms it.
                if (wasReturning || returnWasAttempted)
                    watchdog.ReturnAttempted = true;
                watchdog.LastDriverCommandUtc = DateTime.UtcNow;
                _driveOwners.Remove(id);

                // Record who stopped the rover.
                _driveLog.Append("stop", id, userId);

                // Clear local motor state even when disconnected, but do not claim the rover received the stop.
                if (!wasConnected || !rover.IsConnected)
                {
                    failure = StopFailure.Disconnected;
                    return false;
                }

                return true;
            }
        }

        // Try each configured host. A connection failure is logged and does not
        // prevent other rovers from connecting; cancellation still propagates.
        public async Task ConnectAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (KeyValuePair<string, Rover> entry in _rovers)
            {
                try
                {
                    await entry.Value.ConnectAsync(_hosts[entry.Key], cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Rover {RoverId} at {Host} is not reachable; starting without it.",
                        entry.Key, _hosts[entry.Key]);
                }
            }
        }

        // Signal the return task to stop and retain the first interruption reason
        // for history. Callers decide how to update the route and motor state.
        private static void CancelReturn(RoverWatchdogState watchdog, string outcome, string userId)
        {
            // Requirement 7: record who interrupted an active return, without overwriting an earlier outcome.
            if (watchdog.IsReturning && watchdog.CurrentReturn is { } attempt && attempt.Outcome is null)
            {
                attempt.Outcome = outcome;
                attempt.Detail = userId;
            }
            watchdog.ReturnCancellation?.Cancel();
            watchdog.ReturnAttempted = false;
        }

        // After an interrupted return, discard the portion beyond the nearest
        // saved waypoint and attach the current pose to the remaining home route.
        private static void RebaseTrailAtCurrentPose(RoverWatchdogState watchdog, RoverPose currentPose)
        {
            if (watchdog.Trail.Count == 0)
            {
                watchdog.Trail.Add(currentPose);
                return;
            }

            // Preserve the recorded path from home to the point nearest a mid-return takeover.
            int nearestIndex = 0;
            double nearestDistanceSquared = double.MaxValue;
            for (int i = 0; i < watchdog.Trail.Count; i++)
            {
                double dx = watchdog.Trail[i].XCm - currentPose.XCm;
                double dy = watchdog.Trail[i].YCm - currentPose.YCm;
                double distanceSquared = dx * dx + dy * dy;
                if (distanceSquared < nearestDistanceSquared)
                {
                    nearestIndex = i;
                    nearestDistanceSquared = distanceSquared;
                }
            }

            List<RoverPose> route = watchdog.Trail.Take(nearestIndex + 1).ToList();
            if (route[^1] != currentPose)
                route.Add(currentPose);
            watchdog.Trail.Clear();
            watchdog.Trail.AddRange(route);
        }

        // Periodically start one return after a driver has been quiet long enough.
        // The shared lock keeps decisions and state changes together with API requests.
        private async Task WatchdogLoopAsync(CancellationToken cancellationToken)
        {
            using var timer = new PeriodicTimer(WatchdogCheckInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    lock (_driveLock)
                    {
                        DateTime now = DateTime.UtcNow;
                        foreach (KeyValuePair<string, RoverWatchdogState> entry in _watchdogs)
                        {
                            // Skip disabled, not-yet-due, already-attempted, or still-running returns.
                            RoverWatchdogState watchdog = entry.Value;
                            if (watchdog.ReturnAfter is not { } returnAfter ||
                                watchdog.LastDriverCommandUtc is not { } lastCommand ||
                                watchdog.ReturnAttempted ||
                                now - lastCommand < returnAfter ||
                                watchdog.ReturnTask is { IsCompleted: false })
                            {
                                continue;
                            }

                            Rover rover = _rovers[entry.Key];
                            // A short quiet-time setting can expire before the motor dead-man timeout.
                            // Stop first so the final outbound motion is included in the return trail.
                            rover.Stop();
                            if (watchdog.Trail.Count <= 1)
                            {
                                watchdog.ReturnAttempted = true;
                                continue;
                            }

                            try
                            {
                                StartReturnLocked(entry.Key, rover, watchdog, "watchdog", cancellationToken);
                            }
                            catch (IOException ex)
                            {
                                watchdog.ReturnAttempted = true;
                                _logger.LogError(ex, "Requirement 7: could not record return start for rover {RoverId}; return not started.", entry.Key);
                                continue;
                            }
                            catch (UnauthorizedAccessException ex)
                            {
                                watchdog.ReturnAttempted = true;
                                _logger.LogError(ex, "Requirement 7: could not record return start for rover {RoverId}; return not started.", entry.Key);
                                continue;
                            }

                            _logger.LogInformation(
                                "Driver quiet for {QuietTime}; watchdog is returning rover {RoverId} along its saved trail.",
                                returnAfter,
                                entry.Key);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        // Called while _driveLock is held. Both manual and watchdog returns use
        // the same simplified homeward waypoints and navigation safety checks.
        private Guid StartReturnLocked(string id, Rover rover, RoverWatchdogState watchdog, string reason, CancellationToken cancellationToken)
        {
            IReadOnlyList<RoverPose> waypoints = TrailSimplifier.CreateReturnWaypoints(watchdog.Trail);
            CancellationTokenSource returnCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ReturnAttempt attempt = new()
            {
                Driver = watchdog.LastDriverUserId,
                Reason = reason,
                LastPose = rover.EstimatedPose
            };
            bool recorded = false;
            try
            {
                // Never start movement if the return cannot first be recorded.
                _returnHistory.Start(attempt.Id, id, attempt.Driver, reason);
                recorded = true;
            }
            finally
            {
                if (!recorded)
                    returnCancellation.Dispose();
            }

            // Capture settings for this attempt before launching it in the background.
            watchdog.ReturnAttempted = true;
            watchdog.IsReturning = true;
            watchdog.CurrentReturn = attempt;
            watchdog.ReturnCancellation = returnCancellation;
            int power = watchdog.ReturnPower;
            double homeRadius = watchdog.HomeRadiusCm;
            watchdog.ReturnTask = Task.Run(() =>
                ReturnAlongTrailAsync(id, rover, watchdog, waypoints, returnCancellation, attempt, power, homeRadius));
            return attempt.Id;
        }

        // Navigate home asynchronously, recording completion, interruption, or
        // failure. The deadline covers the entire attempt, not each waypoint.
        private async Task ReturnAlongTrailAsync(
            string roverId,
            Rover rover,
            RoverWatchdogState watchdog,
            IReadOnlyList<RoverPose> waypoints,
            CancellationTokenSource returnCancellation,
            ReturnAttempt attempt,
            int power,
            double homeRadius)
        {
            CancellationToken cancellationToken = returnCancellation.Token;
            DateTime deadline = DateTime.UtcNow + MaxReturnTime;
            try
            {
                // Requirement 4: attempt a direct route only when it is shorter than the saved trail.
                var returnWaypoints = waypoints.ToList();
                RoverPose? initialPose = rover.EstimatedPose;
                if (watchdog.ShortcutEnabled && initialPose is not null && waypoints.Count > 1 &&
                    IsShortcutShorter(initialPose, waypoints))
                {
                    List<RoverPose> shortcutTrail = new() { initialPose };
                    bool shortcutReached = await NavigateToAsync(
                        rover, waypoints[^1], true, shortcutTrail, power, homeRadius, deadline, cancellationToken);
                    if (shortcutReached)
                    {
                        returnWaypoints.Clear();
                        _logger.LogInformation("Requirement 4: rover {RoverId} reached home using a shortcut.", roverId);
                    }
                    else
                    {
                        // Requirement 4: retrace any shortcut movement before resuming the saved route.
                        shortcutTrail.Reverse();
                        returnWaypoints.InsertRange(0, shortcutTrail);
                        _logger.LogInformation("Requirement 4: shortcut unavailable for rover {RoverId}; retracing.", roverId);
                    }
                }

                // The final waypoint uses the configured home radius; intermediate
                // points use the fixed waypoint tolerance.
                for (int i = 0; i < returnWaypoints.Count; i++)
                {
                    double tolerance = i == returnWaypoints.Count - 1 ? homeRadius : WaypointToleranceCm;
                    if (!await NavigateToAsync(rover, returnWaypoints[i], false, null, power, tolerance, deadline, cancellationToken))
                    {
                        lock (_driveLock)
                        {
                            if (cancellationToken.IsCancellationRequested)
                                return;
                            rover.Stop();
                            // Requirement 7: a route that cannot be checked is not a successful return.
                            attempt.Outcome = DateTime.UtcNow >= deadline ? "timeout" : "path_unavailable";
                            if (rover.EstimatedPose is { } currentPose)
                                RebaseTrailAtCurrentPose(watchdog, currentPose);
                        }
                        _logger.LogWarning(
                            "Requirement 4: rover {RoverId} stopped because its return path could not be verified.", roverId);
                        return;
                    }
                }

                lock (_driveLock)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    rover.Stop();
                    // Requirement 7: mark success only after the return has reached home and stopped.
                    attempt.Outcome = "completed";
                    watchdog.IsReturning = false;
                    watchdog.Trail.Clear();
                    if (rover.EstimatedPose is { } homePose)
                    {
                        // Keep the selected home fixed even when the rover stops within its radius.
                        watchdog.Trail.Add(watchdog.Home ?? homePose);
                        if (watchdog.Home != homePose)
                            watchdog.Trail.Add(homePose);
                        watchdog.BreadcrumbDistance.Reset(homePose);
                    }
                }
                _logger.LogInformation("Watchdog return completed for rover {RoverId}.", roverId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (IOException ex)
            {
                // Stop motion if the trail cannot be saved, and report the persistence failure.
                lock (_driveLock)
                {
                    rover.Motors.Stop();
                    attempt.Outcome ??= "failed";
                    attempt.Detail ??= "Trail storage failed.";
                    watchdog.IsReturning = false;
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }
                _logger.LogError(ex, "Watchdog return for rover {RoverId} stopped because its trail could not be saved.", roverId);
            }
            catch (UnauthorizedAccessException ex)
            {
                // Stop motion if the trail cannot be saved, and report the persistence failure.
                lock (_driveLock)
                {
                    rover.Motors.Stop();
                    attempt.Outcome ??= "failed";
                    attempt.Detail ??= "Trail storage access was denied.";
                    watchdog.IsReturning = false;
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }
                _logger.LogError(ex, "Watchdog return for rover {RoverId} stopped because its trail could not be saved.", roverId);
            }
            catch (Exception ex)
            {
                lock (_driveLock)
                {
                    // Requirement 7: unexpected return errors are failures, not successful arrivals.
                    rover.Motors.Stop();
                    attempt.Outcome ??= "failed";
                    attempt.Detail ??= "Unexpected error; see API logs.";
                    watchdog.IsReturning = false;
                }
                _logger.LogError(ex, "Requirement 7: unexpected return failure for rover {RoverId}.", roverId);
                throw;
            }
            finally
            {
                // Attempt to finish the history entry and always release the token source.
                // Reference checks avoid clearing a different attempt's state.
                string outcome;
                string? detail;
                lock (_driveLock)
                {
                    watchdog.IsReturning = false;
                    if (ReferenceEquals(watchdog.ReturnCancellation, returnCancellation))
                        watchdog.ReturnCancellation = null;
                    if (ReferenceEquals(watchdog.CurrentReturn, attempt))
                        watchdog.CurrentReturn = null;
                    // Requirement 7: an API shutdown or unexpected failure must not look like success.
                    outcome = attempt.Outcome ?? (cancellationToken.IsCancellationRequested ? "interrupted" : "failed");
                    detail = attempt.Detail;
                }
                try
                {
                    _returnHistory.Finish(attempt.Id, roverId, attempt.Driver, outcome, detail, attempt.Reason, attempt.DistanceCm);
                }
                catch (IOException ex)
                {
                    _logger.LogError(ex, "Requirement 7: could not record return outcome for rover {RoverId}.", roverId);
                    throw;
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogError(ex, "Requirement 7: access denied recording return outcome for rover {RoverId}.", roverId);
                    throw;
                }
                finally
                {
                    returnCancellation.Dispose();
                }
            }
        }

        // Requirement 4: compare the direct distance home with the sum of the recorded segments.
        private static bool IsShortcutShorter(RoverPose current, IReadOnlyList<RoverPose> waypoints)
        {
            double trailLength = 0;
            RoverPose previous = current;
            foreach (RoverPose waypoint in waypoints)
            {
                trailLength += DistanceBetween(previous, waypoint);
                previous = waypoint;
            }
            return DistanceBetween(current, waypoints[^1]) + WaypointToleranceCm < trailLength;
        }

        // Straight-line distance in the estimated X/Y plane, in centimeters.
        private static double DistanceBetween(RoverPose a, RoverPose b) =>
            Math.Sqrt(Math.Pow(a.XCm - b.XCm, 2) + Math.Pow(a.YCm - b.YCm, 2));

        // Requirement 4: the ultrasonic ray and front IR sensors approximate clearance, not a full map.
        private static bool HasClearReadings(Rover rover, DateTime after, double requiredDistanceCm) =>
            AreReadingsClear(rover.IsConnected, DateTime.Now, after,
                rover.Distance.LastUpdated, rover.Distance.DistanceCm,
                rover.IrLeft.LastUpdated, rover.IrLeft.ObstacleDetected,
                rover.IrRight.LastUpdated, rover.IrRight.ObstacleDetected, requiredDistanceCm);

        private static bool AreReadingsClear(
            bool connected, DateTime now, DateTime after,
            DateTime? distanceUpdated, double? distance,
            DateTime? leftUpdated, bool leftBlocked,
            DateTime? rightUpdated, bool rightBlocked,
            double requiredDistanceCm)
        {
            // Requirement 4: missing, outdated, or blocked readings cannot establish a clear path.
            bool Fresh(DateTime? updated) =>
                updated is { } time && time > after && time <= now && now - time <= SensorMaxAge;

            return connected &&
                Fresh(distanceUpdated) && Fresh(leftUpdated) && Fresh(rightUpdated) &&
                !leftBlocked && !rightBlocked &&
                // No echo (null) or a nonpositive reading means nothing in range;
                // the IR sensors also check for close obstacles.
                (distance is not { } d || d <= 0 || d >= requiredDistanceCm);
        }

        // Repeatedly turn or drive toward one waypoint. False means the deadline
        // expired or usable clearance could not be established; cancellation throws.
        private async Task<bool> NavigateToAsync( Rover rover, RoverPose waypoint, bool shortcut, List<RoverPose>? shortcutTrail,
    int power, double tolerance, DateTime deadlineUtc, CancellationToken cancellationToken)
        {
            // Requirement 4: readings for forward travel must arrive after the latest turn stopped.
            DateTime readingsAfter = DateTime.MinValue;
            DateTime? waitingSince = null;
            bool turning = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_driveLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow >= deadlineUtc)
                    {
                        rover.Stop();
                        return false;
                    }

                    RoverPose current = rover.EstimatedPose ??
                        throw new InvalidOperationException("Cannot return without an estimated pose.");
                    (int left, int right, bool reached) = ReturnCommand(current, waypoint, power, tolerance);
                    if (reached)
                    {
                        rover.Stop();
                        // Stopping adds motion since the last command; check the resulting pose too.
                        RoverPose stopped = rover.EstimatedPose ??
                            throw new InvalidOperationException("Cannot return without an estimated pose.");
                        if (DistanceBetween(stopped, waypoint) <= tolerance)
                            return true;
                        readingsAfter = DateTime.Now;
                        waitingSince = readingsAfter;
                        turning = false;
                        continue;
                    }

                    bool needsTurn = left != right;
                    if (needsTurn)
                    {
                        // Turning in place doesn't move the rover forward, so don't block it on the sensors.
                        turning = true;
                        waitingSince = null;
                        rover.Drive(left, right);
                    }
                    else
                    {
                        if (turning)
                        {
                            rover.Stop();
                            readingsAfter = DateTime.Now;
                            waitingSince = readingsAfter;
                            turning = false;
                        }

                        // A shortcut requires clearance to its target plus a buffer;
                        // the saved route requires the ordinary forward buffer.
                        double clearance = shortcut
                            ? DistanceBetween(current, waypoint) + ReturnClearanceCm
                            : ReturnClearanceCm;
                        // Requirement 5: require current sensor readings for every return, even without shortcuts.
                        if (!HasClearReadings(rover, readingsAfter, clearance))
                        {
                            rover.Stop();
                            if (waitingSince is null)
                                waitingSince = DateTime.Now;
                            if (DateTime.Now - waitingSince >= SensorMaxAge)
                            {
                                if (shortcutTrail is not null && rover.EstimatedPose is { } stopped)
                                    shortcutTrail.Add(stopped);
                                return false;
                            }
                        }
                        else
                        {
                            waitingSince = null;
                            rover.Drive(left, right);
                            if (shortcutTrail is not null && rover.EstimatedPose is { } point)
                                shortcutTrail.Add(point);
                        }
                    }
                }
                await Task.Delay(WatchdogCheckInterval, cancellationToken);
            }
        }

        // Return a motor command rather than moving the rover here. Normalize the
        // heading error to choose the shorter turn, then drive straight when aligned.
        private static (int Left, int Right, bool Reached) ReturnCommand(RoverPose current, RoverPose target, int power, double tolerance)
        {
            double deltaX = target.XCm - current.XCm;
            double deltaY = target.YCm - current.YCm;
            if (Math.Sqrt(deltaX * deltaX + deltaY * deltaY) <= tolerance)
                return (0, 0, true);

            double targetHeading = Math.Atan2(deltaY, deltaX) * 180 / Math.PI;
            double headingError = (targetHeading - current.HeadingDegrees) % 360;
            if (headingError > 180)
                headingError -= 360;
            else if (headingError < -180)
                headingError += 360;

            // Turn toward the previous trail point before driving forward to it.
            if (Math.Abs(headingError) > HeadingToleranceDegrees)
                return headingError > 0
                    ? (-power, power, false)
                    : (power, -power, false);

            return (power, power, false);
        }

        // Stop the watchdog, cancel and await any return tasks, then dispose
        // each rover so background activity does not outlive the manager.
        public async ValueTask DisposeAsync()
        {
            _watchdogCancellation.Cancel();
            await _watchdogTask;

            Task[] returnTasks;
            lock (_driveLock)
            {
                foreach (RoverWatchdogState watchdog in _watchdogs.Values)
                    watchdog.ReturnCancellation?.Cancel();
                returnTasks = _watchdogs.Values
                    .Select(watchdog => watchdog.ReturnTask)
                    .OfType<Task>()
                    .ToArray();
            }
            await Task.WhenAll(returnTasks);
            _watchdogCancellation.Dispose();

            foreach (Rover rover in _rovers.Values)
            {
                await rover.DisposeAsync();
            }
        }
    }

}
