using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RoverProject;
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

        private sealed class RoverWatchdogState
        {
            public TimeSpan? ReturnAfter { get; init; }
            public DateTime? LastDriverCommandUtc { get; set; }
            public List<RoverPose> Trail { get; } = new();
            public bool ReturnAttempted { get; set; }
            public bool IsReturning { get; set; }
            public CancellationTokenSource? ReturnCancellation { get; set; }
            public Task? ReturnTask { get; set; }
        }

        private readonly DriveLog _driveLog;
        private readonly PoseTrailLog _poseTrail;
        private readonly ILogger<RoverManager> _logger;
        private readonly CancellationTokenSource _watchdogCancellation = new();
        private readonly Task _watchdogTask;

        private static readonly TimeSpan WatchdogCheckInterval = TimeSpan.FromMilliseconds(100);
        private const int ReturnPower = 20;
        private const double WaypointToleranceCm = 2;
        private const double HeadingToleranceDegrees = 12;

        public RoverManager(
            IConfiguration configuration,
            DriveLog driveLog,
            PoseTrailLog poseTrail,
            ILogger<RoverManager> logger)
        {
            _driveLog = driveLog;
            _poseTrail = poseTrail;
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
                RoverWatchdogState watchdog = new() { ReturnAfter = returnAfter };
                _rovers.Add(id, rover);
                _hosts.Add(id, host);
                _watchdogs.Add(id, watchdog);

                // Save the estimator's initial relative origin as this run's home point.
                if (rover.EstimatedPose is { } homePose)
                {
                    watchdog.Trail.Add(homePose);
                    _poseTrail.Append(id, homePose, isHome: true);
                }
                rover.EstimatedPoseUpdated += pose => RecordPose(id, watchdog, pose);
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

        private void RecordPose(string roverId, RoverWatchdogState watchdog, RoverPose pose)
        {
            lock (_driveLock)
            {
                // Keep the active route to driver-created points; return motion is logged but not added to it.
                if (!watchdog.IsReturning)
                    watchdog.Trail.Add(pose);
                _poseTrail.Append(roverId, pose);
            }
        }

        public bool TryGetRover(string id, out Rover? rover)
        {
            return _rovers.TryGetValue(id, out rover);
        }

        // Sends a drive command unless another user still holds the active control window.
        public bool TryDrive(string id, string userId, int left, int right)
        {
            if (!TryGetRover(id, out Rover? rover) || rover is null)
                return false;

            lock (_driveLock)
            {
                DateTime now = DateTime.UtcNow;

                // A different user may take control only after the current driver goes quiet.
                if (_driveOwners.TryGetValue(id, out DriveOwner? owner) &&
                    !string.Equals(owner.UserId, userId, StringComparison.Ordinal) &&
                    now - owner.LastCommandUtc < Rover.DriveTimeout)
                {
                    return false;
                }

                RoverWatchdogState watchdog = _watchdogs[id];
                bool wasReturning = watchdog.IsReturning;
                CancelReturn(watchdog);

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
                _driveOwners[id] = new DriveOwner
                {
                    UserId = userId,
                    LastCommandUtc = commandTime
                };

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
                CancelReturn(watchdog);
                rover.Stop();
                watchdog.IsReturning = false;
                if (wasReturning)
                {
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }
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

        private static void CancelReturn(RoverWatchdogState watchdog)
        {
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

                            watchdog.ReturnAttempted = true;
                            watchdog.IsReturning = true;
                            watchdog.ReturnCancellation = returnCancellation;
                            _logger.LogInformation(
                                "Driver quiet for {QuietTime}; watchdog is returning rover {RoverId} along its saved trail.",
                                returnAfter,
                                entry.Key);
                            watchdog.ReturnTask = Task.Run(() =>
                                ReturnAlongTrailAsync(entry.Key, rover, watchdog, waypoints, returnCancellation));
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
            CancellationTokenSource returnCancellation)
        {
            CancellationToken cancellationToken = returnCancellation.Token;
            try
            {
                foreach (RoverPose waypoint in waypoints)
                {
                    bool reached = false;
                    while (!reached)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        lock (_driveLock)
                        {
                            if (cancellationToken.IsCancellationRequested)
                                return;

                            RoverPose currentPose = rover.EstimatedPose ??
                                throw new InvalidOperationException(
                                    $"Rover '{roverId}' lost its calibration during watchdog return.");
                            (int left, int right, reached) = ReturnCommand(currentPose, waypoint);
                            if (reached)
                                rover.Stop();
                            else
                                rover.Drive(left, right);
                        }

                        if (!reached)
                            await Task.Delay(WatchdogCheckInterval, cancellationToken);
                    }
                }

                lock (_driveLock)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    rover.Stop();
                    watchdog.IsReturning = false;
                    watchdog.Trail.Clear();
                    if (rover.EstimatedPose is { } homePose)
                        watchdog.Trail.Add(homePose);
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
                    watchdog.IsReturning = false;
                    if (rover.EstimatedPose is { } currentPose)
                        RebaseTrailAtCurrentPose(watchdog, currentPose);
                }
                _logger.LogError(ex, "Watchdog return for rover {RoverId} stopped because its trail could not be saved.", roverId);
            }
            finally
            {
                lock (_driveLock)
                {
                    watchdog.IsReturning = false;
                    if (ReferenceEquals(watchdog.ReturnCancellation, returnCancellation))
                        watchdog.ReturnCancellation = null;
                }
                returnCancellation.Dispose();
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
