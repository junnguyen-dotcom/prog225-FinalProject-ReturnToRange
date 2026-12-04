using System.Net.WebSockets;
using System.Text;

namespace RoverProject.Provided;

// =====================================================================
//  PROVIDED CODE -- you do not need to change this file.
//  It moves whole WebSocket messages to and from the rover.
//  Your RoverConnection class decides WHAT to send and what the
//  received messages MEAN.
// =====================================================================

/// <summary>A WebSocket connection to the rover's camera board.</summary>
public sealed class WebSocketLink : IAsyncDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);   // a WebSocket allows one send at a time
    private ClientWebSocket? _socket;

    /// <summary>The port that accepted the connection, or null before connecting.</summary>
    public int? Port { get; private set; }

    public bool IsOpen => _socket?.State == WebSocketState.Open;

    /// <summary>Tries each port in turn and keeps the first one that answers (5 s timeout each).</summary>
    public async Task ConnectAsync(string host, int[] ports, CancellationToken ct)
    {
        Exception? last = null;
        foreach (int port in ports)
        {
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.Zero;  // the rover has its own keep-alive rule
            socket.Options.Proxy = null;                       // the rover is on the local network
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(new Uri($"ws://{host}:{port}"), timeout.Token);
                _socket = socket;
                Port = port;
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                socket.Dispose();
                last = ex;
            }
        }
        throw new InvalidOperationException(
            $"No rover answered at {host} on port(s) {string.Join(", ", ports)}.", last);
    }

    public Task SendBinaryAsync(byte[] data, CancellationToken ct) =>
        SendAsync(data, WebSocketMessageType.Binary, ct);

    public Task SendTextAsync(string text, CancellationToken ct) =>
        SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

    private async Task SendAsync(byte[] data, WebSocketMessageType type, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            if (_socket is { State: WebSocketState.Open } socket)
                await socket.SendAsync(data, type, endOfMessage: true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// Receives messages until the connection closes or ct is cancelled.
    /// Binary messages go to onBinary, text messages to onText.
    /// </summary>
    public async Task ReceiveLoopAsync(Action<byte[]> onBinary, Action<string> onText, CancellationToken ct)
    {
        if (_socket is not { } socket)
            throw new InvalidOperationException("Connect first.");

        var buffer = new byte[1024];
        using var message = new MemoryStream();
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Close)
                return;
            if (result.MessageType == WebSocketMessageType.Binary)
                onBinary(message.ToArray());
            else
                onText(Encoding.UTF8.GetString(message.ToArray()));
        }
    }

    public async Task CloseAsync()
    {
        if (_socket is { State: WebSocketState.Open } socket)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
            }
            catch (Exception) { /* the rover may already be gone */ }
        }
    }

    public ValueTask DisposeAsync()
    {
        _socket?.Dispose();
        _socket = null;
        return ValueTask.CompletedTask;
    }
}
