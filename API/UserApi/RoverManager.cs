using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RoverProject;
using RoverProject.Sensors;
using UserApi.Api;

namespace UserApi
{
    public sealed class RoverManager : IAsyncDisposable
    {
        private readonly Dictionary<string, Rover> _rovers = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _hosts = new(StringComparer.OrdinalIgnoreCase);

        // Protects ownership changes when multiple API requests arrive together.
        private readonly object _driveLock = new();

        // Stores the current driver's identity and most recent command time per rover.
        private readonly Dictionary<string, DriveOwner> _driveOwners =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, RoverWatchdogState> _watchdogs =
            new(StringComparer.OrdinalIgnoreCase);

        // Records who currently controls a rover and when they last sent a drive command.
        private sealed class DriveOwner
        {
            public string UserId { get; init; } = "";
            public DateTime LastCommandUtc { get; set; }
        }

        //3. Watchdog starts return when the driver has been quiet longer than the settings.
        private sealed class RoverWatchdogState
        {
            public TimeSpan? ReturnAfter { get; init; }
            // Requirement 4: opt in to the simulator-first shortcut rather than enabling it on every rover.
            public bool ShortcutEnabled { get; init; }
            public DateTime? LastDriverCommandUtc { get; set; }
            // Requirement 6: retain the last driver even when the ordinary drive lock is released.
            public string? LastDriverUserId { get; set; }
            public List<RoverPose> Trail { get; } = new();
            // Extension: count outbound distance separately for each rover.
            public BreadcrumbDistanceTracker BreadcrumbDistance { get; } = new();
            public bool ReturnAttempted { get; set; }
            public bool IsReturning { get; set; }
            public CancellationTokenSource? ReturnCancellation { get; set; }
            public Task? ReturnTask { get; set; }
            public ReturnAttempt? CurrentReturn { get; set; }
        }

        // Requirement 7: keep each return's identity and outcome separate from later driver commands.
        private sealed class ReturnAttempt
        {
            public Guid Id { get; } = Guid.NewGuid();
            public string? Driver { get; init; }
            public string? Outcome { get; set; }
            public string? Detail { get; set; }
        }

        private readonly DriveLog _driveLog;
        private readonly PoseTrailLog _poseTrail;
        private readonly ReturnHistoryLog _returnHistory;
        private readonly BreadcrumbStore _breadcrumbs;
        private readonly CameraStreamHub _cameraHub;
        private readonly ILogger<RoverManager> _logger;
        private readonly CancellationTokenSource _watchdogCancellation = new();
        private readonly Task _watchdogTask;

        private static readonly TimeSpan WatchdogCheckInterval = TimeSpan.FromMilliseconds(100);
        private const int ReturnPower = 20;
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

                RoverCalibration? calibration = ReadCalibration(section, id);
                TimeSpan? returnAfter = ReadReturnAfter(section, id);
                if (returnAfter is not null && calibration is null)
                {
                    throw new InvalidOperationException(
                        $"Rover '{id}' needs calibration to enable its watchdog return.");
                }

                Rover rover = new(calibration);
                RoverWatchdogState watchdog = new()
                {
                    ReturnAfter = returnAfter,
                    ShortcutEnabled = section.GetValue<bool>("Watchdog:ShortcutEnabled")
                };
                _rovers.Add(id, rover);
                _hosts.Add(id, host);
                _watchdogs.Add(id, watchdog);

                // Save the estimator's initial relative origin as this run's home point.
                if (rover.EstimatedPose is { } homePose)
                {
                    watchdog.Trail.Add(homePose);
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

            _watchdogTask = Task.Run(() => WatchdogLoopAsync(_watchdogCancellation.Token));
        }

        public IReadOnlyCollection<string> RoverIds => _rovers.Keys;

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

        private void RecordPose(string roverId, Rover rover, RoverWatchdogState watchdog, RoverPose pose)
        {
            lock (_driveLock)
            {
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
                    watchdog.BreadcrumbDistance.ObserveReturn(pose);
                _poseTrail.Append(roverId, pose);
            }
        }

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

        public bool TryGetRover(string id, out Rover? rover)
        {
            return _rovers.TryGetValue(id, out rover);
        }

        // Sends a drive command unless another user still holds the active control window.
        public bool TryDrive(string id, string userId, int left, int right, bool isAdmin)
        {
            if (!TryGetRover(id, out Rover? rover) || rover is null)
                return false;

            lock (_driveLock)
            {
                DateTime now = DateTime.UtcNow;
                RoverWatchdogState watchdog = _watchdogs[id];

                // Requirement 6: only the original driver or an admin may interrupt a return.
                if (watchdog.IsReturning &&
                    !isAdmin &&
                    !string.Equals(watchdog.LastDriverUserId, userId, StringComparison.Ordinal))
                {
                    return false;
                }

                // Outside a return, keep the existing short manual-control window.
                if (!watchdog.IsReturning &&
                    _driveOwners.TryGetValue(id, out DriveOwner? owner) &&
                    !string.Equals(owner.UserId, userId, StringComparison.Ordinal) &&
                    now - owner.LastCommandUtc < Rover.DriveTimeout)
                {
                    return false;
                }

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
        {
            if (!TryGetRover(id, out Rover? rover) || rover is null)
                return false;

            lock (_driveLock)
            {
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

                return true;
            }
        }

        public async Task ConnectAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (KeyValuePair<string, Rover> entry in _rovers)
            {
                await entry.Value.ConnectAsync(_hosts[entry.Key], cancellationToken);
            }
        }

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
                            RoverWatchdogState watchdog = entry.Value;
                            if (watchdog.ReturnAfter is not { } returnAfter ||
                                watchdog.LastDriverCommandUtc is not { } lastCommand ||
                                watchdog.ReturnAttempted ||
                                now - lastCommand < returnAfter ||
                                watchdog.ReturnTask is { IsCompleted: false })
                            {
                                continue;
                            }

                            if (watchdog.Trail.Count <= 1)
                            {
                                watchdog.ReturnAttempted = true;
                                continue;
                            }

                            // Reverse the recorded driver path, excluding its current endpoint.
                            RoverPose[] waypoints = watchdog.Trail
                                .Take(watchdog.Trail.Count - 1)
                                .Reverse()
                                .ToArray();
                            Rover rover = _rovers[entry.Key];
                            CancellationTokenSource returnCancellation =
                                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                            // Requirement 7: do not start an unrecorded return if the history file cannot be written.
                            ReturnAttempt attempt = new() { Driver = watchdog.LastDriverUserId };
                            try
                            {
                                _returnHistory.Start(attempt.Id, entry.Key, attempt.Driver);
                            }
                            catch (IOException ex)
                            {
                                returnCancellation.Dispose();
                                watchdog.ReturnAttempted = true;
                                _logger.LogError(ex, "Requirement 7: could not record return start for rover {RoverId}; return not started.", entry.Key);
                                continue;
                            }
                            catch (UnauthorizedAccessException ex)
                            {
                                returnCancellation.Dispose();
                                watchdog.ReturnAttempted = true;
                                _logger.LogError(ex, "Requirement 7: could not record return start for rover {RoverId}; return not started.", entry.Key);
                                continue;
                            }

                            watchdog.ReturnAttempted = true;
                            watchdog.IsReturning = true;
                            watchdog.CurrentReturn = attempt;
                            watchdog.ReturnCancellation = returnCancellation;
                            _logger.LogInformation(
                                "Driver quiet for {QuietTime}; watchdog is returning rover {RoverId} along its saved trail.",
                                returnAfter,
                                entry.Key);
                            watchdog.ReturnTask = Task.Run(() =>
                                ReturnAlongTrailAsync(entry.Key, rover, watchdog, waypoints, returnCancellation, attempt));
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private async Task ReturnAlongTrailAsync(
            string roverId,
            Rover rover,
            RoverWatchdogState watchdog,
            IReadOnlyList<RoverPose> waypoints,
            CancellationTokenSource returnCancellation,
            ReturnAttempt attempt)
        {
            CancellationToken cancellationToken = returnCancellation.Token;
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
                        rover, waypoints[^1], true, shortcutTrail, cancellationToken);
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

                foreach (RoverPose waypoint in returnWaypoints)
                {
                    if (!await NavigateToAsync(rover, waypoint, false, null, cancellationToken))
                    {
                        lock (_driveLock)
                        {
                            if (cancellationToken.IsCancellationRequested)
                                return;
                            rover.Stop();
                            // Requirement 7: a route that cannot be checked is not a successful return.
                            attempt.Outcome = "path_unavailable";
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
                    _returnHistory.Finish(attempt.Id, roverId, attempt.Driver, outcome, detail);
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
                distance is { } measuredDistance && measuredDistance >= requiredDistanceCm;
        }

        private async Task<bool> NavigateToAsync(
            Rover rover,
            RoverPose waypoint,
            bool shortcut,
            List<RoverPose>? shortcutTrail,
            CancellationToken cancellationToken)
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
                    RoverPose current = rover.EstimatedPose ??
                        throw new InvalidOperationException("Cannot return without an estimated pose.");
                    (int left, int right, bool reached) = ReturnCommand(current, waypoint);
                    if (reached)
                    {
                        rover.Stop();
                        return true;
                    }

                    bool needsTurn = left != right;
                    if (needsTurn)
                    {
                        // Requirement 5: all returns stop rather than turn with blocked or stale sensors.
                        if (!HasClearReadings(rover, DateTime.MinValue, ReturnClearanceCm))
                        {
                            rover.Stop();
                            if (shortcutTrail is not null && rover.EstimatedPose is { } stopped)
                                shortcutTrail.Add(stopped);
                            return false;
                        }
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

        private static (int Left, int Right, bool Reached) ReturnCommand(RoverPose current, RoverPose target)
        {
            double deltaX = target.XCm - current.XCm;
            double deltaY = target.YCm - current.YCm;
            if (Math.Sqrt(deltaX * deltaX + deltaY * deltaY) <= WaypointToleranceCm)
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
                    ? (-ReturnPower, ReturnPower, false)
                    : (ReturnPower, -ReturnPower, false);

            return (ReturnPower, ReturnPower, false);
        }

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
