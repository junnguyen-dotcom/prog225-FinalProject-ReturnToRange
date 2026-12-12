using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using UserApi.Api;

namespace UserApi.Tests;

public sealed class RouteEndpointStateTests
{
    // The pose and trail are snapshots in the estimator's original coordinate system.
    [Fact]
    public async Task PoseAndTrailReflectEstimatedMotion()
    {
        await using var fixture = new Fixture();
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetPose("sim", out var initial));
        Assert.NotNull(initial);
        Assert.Equal(0, initial.DistanceFromHomeCm);
        Assert.True(fixture.Manager.TryGetRover("sim", out var rover));
        Assert.NotNull(rover);

        rover.Drive(50, 50);
        await Task.Delay(80);
        rover.Stop();

        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetPose("sim", out var moved));
        Assert.NotNull(moved);
        Assert.True(moved.DistanceFromHomeCm > 0);
        Assert.Equal(0, moved.Home.XCm);
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetTrail("sim", out var trail));
        Assert.NotNull(trail);
        Assert.Equal(2, trail.Count);
        Assert.Equal(moved.Pose, trail[1]);
        Assert.Equal(RoverManager.RouteFailure.Disconnected, fixture.Manager.SetHome("sim", out _));
    }

    // Invalid settings and attempts to enable the uncalibrated rover are rejected.
    [Fact]
    public async Task SettingsValidateInputAndKeepDisabledRoversDisabled()
    {
        await using var fixture = new Fixture();
        var good = new RoverManager.ReturnSettingsUpdate(8, 30, 3);
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.UpdateReturnSettings("sim", good, out var saved));
        Assert.NotNull(saved);
        Assert.Equal(8, saved.QuietTimeSeconds);
        Assert.Equal(30, saved.ReturnPower);
        Assert.Equal(3, saved.HomeRadiusCm);
        Assert.True(saved.Enabled);
        Assert.True(saved.ManualEnabled);

        Assert.Equal(RoverManager.RouteFailure.InvalidSettings, fixture.Manager.UpdateReturnSettings("sim",
            new RoverManager.ReturnSettingsUpdate(0, 30, 3), out _));
        Assert.Equal(RoverManager.RouteFailure.InvalidSettings, fixture.Manager.UpdateReturnSettings("sim",
            new RoverManager.ReturnSettingsUpdate(8, 9, 3), out _));
        Assert.Equal(RoverManager.RouteFailure.InvalidSettings, fixture.Manager.UpdateReturnSettings("sim",
            new RoverManager.ReturnSettingsUpdate(8, 30, double.PositiveInfinity), out _));
        Assert.Equal(RoverManager.RouteFailure.Disabled, fixture.Manager.UpdateReturnSettings("real", good, out _));
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetReturnSettings("sim", out var unchanged));
        Assert.Equal(saved, unchanged);
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetReturnSettings("real", out var real));
        Assert.NotNull(real);
        Assert.False(real.Enabled);
        Assert.False(real.ManualEnabled);
        Assert.Null(real.QuietTimeSeconds);

        // A manual-only rover stays automatic-off and the settings API cannot enable it.
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetReturnSettings("manual-only", out var manualOnly));
        Assert.NotNull(manualOnly);
        Assert.False(manualOnly.Enabled);
        Assert.True(manualOnly.ManualEnabled);
        Assert.Null(manualOnly.QuietTimeSeconds);
        Assert.Equal(RoverManager.RouteFailure.Disabled, fixture.Manager.UpdateReturnSettings("manual-only", good, out _));
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetReturnSettings("manual-only", out var stillManualOnly));
        Assert.Equal(manualOnly, stillManualOnly);
        Assert.Equal(RoverManager.RouteFailure.None, fixture.Manager.GetReturnSettings("automatic-only", out var automaticOnly));
        Assert.NotNull(automaticOnly);
        Assert.True(automaticOnly.Enabled);
        Assert.False(automaticOnly.ManualEnabled);
    }

    // Neither a missing estimate nor a disabled or disconnected rover may start a return.
    [Fact]
    public async Task ManualReturnEnforcesOwnershipAndSafetyGates()
    {
        await using var fixture = new Fixture();
        Assert.Equal(RoverManager.RouteFailure.RoverNotFound, fixture.Manager.GetPose("missing", out _));
        Assert.Equal(RoverManager.RouteFailure.Uncalibrated, fixture.Manager.GetTrail("real", out _));
        Assert.Equal(RoverManager.RouteFailure.NotDriver, fixture.Manager.StartManualReturn("sim", "other", false, out _));
        Assert.Equal(RoverManager.RouteFailure.Disconnected, fixture.Manager.StartManualReturn("sim", "admin", true, out _));
        Assert.Equal(RoverManager.RouteFailure.Disabled, fixture.Manager.StartManualReturn("real", "admin", true, out _));
        Assert.Equal(RoverManager.RouteFailure.NotDriver, fixture.Manager.StartManualReturn("manual-only", "other", false, out _));
        Assert.Equal(RoverManager.RouteFailure.Disconnected, fixture.Manager.StartManualReturn("manual-only", "admin", true, out _));
        Assert.Equal(RoverManager.RouteFailure.Disabled, fixture.Manager.StartManualReturn("automatic-only", "admin", true, out _));
        Assert.Empty(fixture.History.GetAll());
    }

    // A manual-only configuration must not bypass the calibration requirement.
    [Fact]
    public async Task ManualReturnCannotBeEnabledWithoutCalibration()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"manual-uncalibrated-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rovers:0:Id"] = "uncalibrated",
                ["Rovers:0:Host"] = "localhost",
                ["Rovers:0:Watchdog:ManualReturnEnabled"] = "true"
            }).Build();
            await using var breadcrumbs = new BreadcrumbStore(Path.Combine(directory, "breadcrumbs"), NullLogger<BreadcrumbStore>.Instance);
            Assert.Throws<InvalidOperationException>(() => new RoverManager(config,
                new DriveLog(Path.Combine(directory, "drive.jsonl")),
                new PoseTrailLog(Path.Combine(directory, "trail.jsonl")),
                new ReturnHistoryLog(Path.Combine(directory, "history.jsonl")),
                breadcrumbs, new CameraStreamHub(), NullLogger<RoverManager>.Instance));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"route-state-{Guid.NewGuid():N}");
        private readonly BreadcrumbStore _breadcrumbs;
        public RoverManager Manager { get; }
        public ReturnHistoryLog History { get; }

        public Fixture()
        {
            Directory.CreateDirectory(_directory);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rovers:0:Id"] = "sim",
                ["Rovers:0:Host"] = "localhost",
                ["Rovers:0:Calibration:LeftSpeedCmPerSecondAt100"] = "40",
                ["Rovers:0:Calibration:RightSpeedCmPerSecondAt100"] = "40",
                ["Rovers:0:Calibration:TrackWidthCm"] = "25",
                ["Rovers:0:Watchdog:ReturnAfterSeconds"] = "60",
                ["Rovers:1:Id"] = "real",
                ["Rovers:1:Host"] = "localhost",
                ["Rovers:2:Id"] = "manual-only",
                ["Rovers:2:Host"] = "localhost",
                ["Rovers:2:Calibration:LeftSpeedCmPerSecondAt100"] = "40",
                ["Rovers:2:Calibration:RightSpeedCmPerSecondAt100"] = "40",
                ["Rovers:2:Calibration:TrackWidthCm"] = "25",
                ["Rovers:2:Watchdog:ManualReturnEnabled"] = "true",
                ["Rovers:3:Id"] = "automatic-only",
                ["Rovers:3:Host"] = "localhost",
                ["Rovers:3:Calibration:LeftSpeedCmPerSecondAt100"] = "40",
                ["Rovers:3:Calibration:RightSpeedCmPerSecondAt100"] = "40",
                ["Rovers:3:Calibration:TrackWidthCm"] = "25",
                ["Rovers:3:Watchdog:ReturnAfterSeconds"] = "60",
                ["Rovers:3:Watchdog:ManualReturnEnabled"] = "false"
            }).Build();
            History = new ReturnHistoryLog(Path.Combine(_directory, "history.jsonl"));
            _breadcrumbs = new BreadcrumbStore(Path.Combine(_directory, "breadcrumbs"), NullLogger<BreadcrumbStore>.Instance);
            Manager = new RoverManager(config, new DriveLog(Path.Combine(_directory, "drive.jsonl")),
                new PoseTrailLog(Path.Combine(_directory, "trail.jsonl")), History, _breadcrumbs,
                new CameraStreamHub(), NullLogger<RoverManager>.Instance);
        }

        public async ValueTask DisposeAsync()
        {
            await Manager.DisposeAsync();
            await _breadcrumbs.DisposeAsync();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
