using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RoverProject;
using UserApi.Api;

namespace UserApi.Tests
{
    [Collection("Isolated rover connection")]
    public sealed class DriverLockTests
    {
        [Fact]
        public async Task SecondDriverIsRefusedUntilFirstStopsOrGoesQuiet()
        {
            await using var fixture = await Fixture.CreateAsync();
            var manager = fixture.Manager;

            Assert.True(manager.TryDrive("r", "alice", 50, 50, false, out var first));
            Assert.Equal(RoverManager.DriveFailure.None, first);

            // Bob is refused while Alice is actively driving; Alice can keep going.
            Assert.False(manager.TryDrive("r", "bob", 50, 50, false, out var second));
            Assert.Equal(RoverManager.DriveFailure.ControlledByAnotherUser, second);
            Assert.True(manager.TryDrive("r", "alice", 50, 50, false));

            // Anyone may stop, which releases the lock.
            Assert.True(manager.StopAndRelease("r", "bob"));
            Assert.True(manager.TryDrive("r", "bob", 50, 50, false));

            // Bob goes quiet, so Alice can take over after the dead-man time.
            await Task.Delay(Rover.DriveTimeout + TimeSpan.FromMilliseconds(200));
            Assert.True(manager.TryDrive("r", "alice", 50, 50, false));
        }

        [Fact]
        public async Task RoverStopsWhenDriverStopsSendingCommands()
        {
            await using var fixture = await Fixture.CreateAsync();
            Assert.True(fixture.Manager.TryGetRover("r", out var rover));
            Assert.True(fixture.Manager.TryDrive("r", "alice", 50, 50, false));
            Assert.True(rover!.Motors.IsMoving);

            await Task.Delay(Rover.DriveTimeout + TimeSpan.FromMilliseconds(400));

            Assert.False(rover.Motors.IsMoving);
        }

        private sealed class Fixture : IAsyncDisposable
        {
            private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lock-{Guid.NewGuid():N}");
            private readonly ManualReturnIntegrationTests.FakeRoverServer _server = new();
            private readonly int[] _originalPorts = (int[])RoverConnection.ControlPorts.Clone();
            private BreadcrumbStore _breadcrumbs = null!;
            public RoverManager Manager { get; private set; } = null!;

            public static async Task<Fixture> CreateAsync()
            {
                var f = new Fixture();
                Directory.CreateDirectory(f._directory);
                RoverConnection.ControlPorts[0] = f._server.Port;
                RoverConnection.ControlPorts[1] = f._server.Port;
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Rovers:0:Id"] = "r",
                    ["Rovers:0:Host"] = "127.0.0.1"
                }).Build();
                f._breadcrumbs = new BreadcrumbStore(Path.Combine(f._directory, "b"), NullLogger<BreadcrumbStore>.Instance);
                f.Manager = new RoverManager(config, new DriveLog(Path.Combine(f._directory, "drive.jsonl")),
                    new PoseTrailLog(Path.Combine(f._directory, "trail.jsonl")),
                    new ReturnHistoryLog(Path.Combine(f._directory, "history.jsonl")),
                    f._breadcrumbs, new CameraStreamHub(), NullLogger<RoverManager>.Instance);
                await f.Manager.ConnectAllAsync();
                return f;
            }

            public async ValueTask DisposeAsync()
            {
                await Manager.DisposeAsync();
                await _breadcrumbs.DisposeAsync();
                await _server.DisposeAsync();
                Array.Copy(_originalPorts, RoverConnection.ControlPorts, _originalPorts.Length);
                Directory.Delete(_directory, recursive: true);
            }
        }
    }
}
