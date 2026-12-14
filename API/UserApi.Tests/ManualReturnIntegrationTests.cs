using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RoverProject;
using UserApi.Api;

namespace UserApi.Tests;

// The connection-port override is isolated from other test collections.
[CollectionDefinition("Isolated rover connection", DisableParallelization = true)]
public sealed class IsolatedRoverConnectionCollection { }

[Collection("Isolated rover connection")]
public sealed class ManualReturnIntegrationTests
{
    // A manual-only rover can start a supervised return without enabling the watchdog.
    [Fact]
    public async Task ManualOnlyReturnStartsAndStillStopsForObstacle()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"manual-return-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await using var server = new FakeRoverServer();
        int[] originalPorts = (int[])RoverConnection.ControlPorts.Clone();
        RoverConnection.ControlPorts[0] = server.Port;
        RoverConnection.ControlPorts[1] = server.Port;

        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Rovers:0:Id"] = "manual",
                ["Rovers:0:Host"] = "127.0.0.1",
                ["Rovers:0:Calibration:LeftSpeedCmPerSecondAt100"] = "40",
                ["Rovers:0:Calibration:RightSpeedCmPerSecondAt100"] = "40",
                ["Rovers:0:Calibration:TrackWidthCm"] = "25",
                ["Rovers:0:Watchdog:ManualReturnEnabled"] = "true"
            }).Build();
            var history = new ReturnHistoryLog(Path.Combine(directory, "history.jsonl"));
            await using var breadcrumbs = new BreadcrumbStore(Path.Combine(directory, "breadcrumbs"), NullLogger<BreadcrumbStore>.Instance);
            await using var manager = new RoverManager(config, new DriveLog(Path.Combine(directory, "drive.jsonl")),
                new PoseTrailLog(Path.Combine(directory, "trail.jsonl")), history, breadcrumbs,
                new CameraStreamHub(), NullLogger<RoverManager>.Instance);
            await manager.ConnectAllAsync();

            Assert.Equal(RoverManager.RouteFailure.None, manager.GetReturnSettings("manual", out var settings));
            Assert.NotNull(settings);
            Assert.False(settings.Enabled);
            Assert.True(settings.ManualEnabled);
            Assert.Null(settings.QuietTimeSeconds);
            Assert.True(manager.TryGetRover("manual", out var rover));
            Assert.NotNull(rover);

            // Create a route locally; the fake socket cannot command a physical rover.
            rover.Drive(50, 50);
            await Task.Delay(350);
            rover.Stop();
            rover.Distance.Update([0x03, 0xE8]); // 100 cm
            rover.IrLeft.Update([0]);
            rover.IrRight.Update([0]);

            Assert.Equal(RoverManager.RouteFailure.None, manager.StartManualReturn("manual", "admin", true, out var returnId));
            Assert.NotNull(returnId);
            rover.Distance.Update([0, 100]); // 10 cm: cancel the active return.

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            ReturnHistoryLog.ReturnRecord? record;
            do
            {
                record = history.GetAll().SingleOrDefault();
                if (record?.Outcome is not null)
                    break;
                await Task.Delay(20, timeout.Token);
            } while (true);

            Assert.Equal(returnId, record.ReturnId);
            Assert.Equal("manual", record.Reason);
            Assert.Equal("obstacle", record.Outcome);
            Assert.False(rover.Motors.IsMoving);
        }
        finally
        {
            Array.Copy(originalPorts, RoverConnection.ControlPorts, originalPorts.Length);
            Directory.Delete(directory, recursive: true);
        }
    }

    // Accept a single loopback WebSocket without connecting to a running simulator or rover.
    internal sealed class FakeRoverServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _connection;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public FakeRoverServer()
        {
            _listener.Start();
            _connection = ServeAsync(_stop.Token);
        }

        private async Task ServeAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken);
            using NetworkStream stream = client.GetStream();
            using var header = new MemoryStream();
            byte[] one = new byte[1];
            while (await stream.ReadAsync(one, cancellationToken) == 1)
            {
                header.WriteByte(one[0]);
                byte[] bytes = header.ToArray();
                int n = bytes.Length;
                if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 &&
                    bytes[n - 2] == 13 && bytes[n - 1] == 10)
                    break;
            }

            string key = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n")
                .Single(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                .Split(':', 2)[1].Trim();
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(
                key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            byte[] response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n");
            await stream.WriteAsync(response, cancellationToken);

            using WebSocket socket = WebSocket.CreateFromStream(stream, true, null, TimeSpan.Zero);
            byte[] buffer = new byte[1024];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    ValueWebSocketReceiveResult message = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
                    if (message.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cancellationToken);
                        break;
                    }
                }
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
            {
                // The rover cancels its receive loop before closing during disposal.
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                await _connection;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
            _stop.Dispose();
        }
    }
}
