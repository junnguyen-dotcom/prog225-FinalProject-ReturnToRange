using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using UserApi.Api;

namespace UserApi.Tests;

public sealed class RoverManagerDriveTests
{
    // A disconnected rover must not receive a command or create a successful drive record.
    [Fact]
    public async Task DisconnectedRoverRejectsDriveWithoutMovingOrLogging()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"rover-drive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rovers:0:Id"] = "rover",
                ["Rovers:0:Host"] = "localhost"
            }).Build();
            string drivePath = Path.Combine(directory, "drive.jsonl");
            await using var breadcrumbs = new BreadcrumbStore(Path.Combine(directory, "breadcrumbs"), NullLogger<BreadcrumbStore>.Instance);
            await using var manager = new RoverManager(config, new DriveLog(drivePath),
                new PoseTrailLog(Path.Combine(directory, "trail.jsonl")),
                new ReturnHistoryLog(Path.Combine(directory, "history.jsonl")),
                breadcrumbs, new CameraStreamHub(), NullLogger<RoverManager>.Instance);

            Assert.True(manager.TryGetRover("rover", out var rover));
            Assert.NotNull(rover);
            Assert.False(manager.TryDrive("rover", "driver", 50, 50, false, out var failure));
            Assert.Equal(RoverManager.DriveFailure.Disconnected, failure);
            Assert.False(rover.Motors.IsMoving);
            Assert.False(File.Exists(drivePath));
            Assert.False(manager.TryDrive("rover", "driver", 50, 50, false));

            // Even while disconnected, a stop clears any local motor state.
            rover.Drive(50, 50);
            Assert.True(rover.Motors.IsMoving);
            Assert.False(manager.StopAndRelease("rover", "driver", out var stopFailure));
            Assert.Equal(RoverManager.StopFailure.Disconnected, stopFailure);
            Assert.False(rover.Motors.IsMoving);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A missing rover is different from a disconnected one.
    [Fact]
    public async Task MissingRoverHasItsOwnFailureReason()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"rover-drive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rovers:0:Id"] = "rover",
                ["Rovers:0:Host"] = "localhost"
            }).Build();
            await using var breadcrumbs = new BreadcrumbStore(Path.Combine(directory, "breadcrumbs"), NullLogger<BreadcrumbStore>.Instance);
            await using var manager = new RoverManager(config, new DriveLog(Path.Combine(directory, "drive.jsonl")),
                new PoseTrailLog(Path.Combine(directory, "trail.jsonl")),
                new ReturnHistoryLog(Path.Combine(directory, "history.jsonl")),
                breadcrumbs, new CameraStreamHub(), NullLogger<RoverManager>.Instance);

            Assert.False(manager.TryDrive("missing", "driver", 50, 50, false, out var failure));
            Assert.Equal(RoverManager.DriveFailure.RoverNotFound, failure);
            Assert.False(manager.StopAndRelease("missing", "driver", out var stopFailure));
            Assert.Equal(RoverManager.StopFailure.RoverNotFound, stopFailure);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
