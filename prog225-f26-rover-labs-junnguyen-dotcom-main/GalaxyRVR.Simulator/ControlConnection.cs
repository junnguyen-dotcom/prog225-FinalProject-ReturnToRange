using System.Net.WebSockets;
using System.Text;

namespace GalaxyRVR.Simulator;

/// <summary>One app connected to the control WebSocket, handled the way ESP32-CAM firmware 1.4.2 does.</summary>
static class ControlConnection
{
    static readonly TimeSpan TelemetryInterval = TimeSpan.FromMilliseconds(50);
    static readonly TimeSpan PongInterval = TimeSpan.FromMilliseconds(200);

    public static async Task RunAsync(HttpContext context, RoverSimulation simulation, SimulatorOptions options)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var remote = $"{context.Connection.RemoteIpAddress}:{context.Connection.RemotePort}";
        var sendLock = new SemaphoreSlim(1, 1);
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

        async Task SendAsync(byte[] data, WebSocketMessageType type)
        {
            await sendLock.WaitAsync(closed.Token);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(data, type, endOfMessage: true, closed.Token);
            }
            finally
            {
                sendLock.Release();
            }
        }

        simulation.OnClientConnected(remote);
        try
        {
            // ws_server.cpp sends the check_info JSON twice, 100 ms apart.
            var hello = Encoding.UTF8.GetBytes(simulation.HelloJson($"http://{context.Request.Host.Host}:{options.VideoPort}/mjpg"));
            await SendAsync(hello, WebSocketMessageType.Text);
            await Task.Delay(100, closed.Token);
            await SendAsync(hello, WebSocketMessageType.Text);

            var telemetry = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TelemetryInterval);
                while (await timer.WaitForNextTickAsync(closed.Token))
                {
                    if (simulation.SendsTelemetry)
                        await SendAsync(simulation.TelemetryFrame(), WebSocketMessageType.Binary);
                }
            });

            var buffer = new byte[1024];
            using var message = new MemoryStream();
            var lastPong = DateTime.MinValue;
            while (socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, closed.Token);
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    break;
                }

                // onWebSocketEvent() answers every event with "pong <millis>", at most every 200 ms.
                if (DateTime.UtcNow - lastPong > PongInterval)
                {
                    lastPong = DateTime.UtcNow;
                    await SendAsync(Encoding.UTF8.GetBytes($"pong {Environment.TickCount64}"), WebSocketMessageType.Text);
                }

                if (result.MessageType == WebSocketMessageType.Text)
                    simulation.OnText(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                else
                    simulation.OnBinary(message.GetBuffer().AsSpan(0, (int)message.Length));
            }

            closed.Cancel();
            try { await telemetry; } catch (OperationCanceledException) { }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            closed.Cancel();
            simulation.OnClientDisconnected(remote);
        }
    }
}
