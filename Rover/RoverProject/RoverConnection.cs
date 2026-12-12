using System;
using System.Collections.Generic;
using System.Text;
using RoverProject.Provided;

namespace RoverProject
{
    /// <summary>
    /// A connection to one rover (or the simulator). It sends frames, keeps the link alive,
    /// and turns what the rover sends back int Frame and RoverInfo objects.
    /// </summary>
    
    public class RoverConnection : IAsyncDisposable
    {
        public const string RoverHost = "192.168.4.1"; //every rover, on its own Wi-Fi network.
        public const string SimulatorHost = "localhost";

        //Our rovers' camera firmware (1.4.1) listens on 8765. Newer firmware uses 30102
        public static readonly int[] ControlPorts = [8765, 30102];

        //The camera firmware drops a client after 2s without a TEXT message, so send one every second
        public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(1);
        private readonly WebSocketLink _link = new();
        private CancellationTokenSource? _cts;
        private Task? _receiveTask;
        private Task? _keepAliveTask;
        public string? Host { get; private set; }
        public int? Port => _link.Port;
        public bool IsConnected => _link.IsOpen;
        public RoverInfo? Info { get; private set; }
        public int FramesReceived { get; private set; }
        public int FramesDropped { get; private set; }

        ///<summary>
        ///Raised for every frame the rover sends (about 20 a second). Runs on a background thread.
        ///</summary>
        public event Action<Frame>? FrameReceived;
        ///<summary>Raised once, when the rover's hello message arrives.</summary>
        public event Action<RoverInfo>? InfoReceived;
        ///<summary>Raised when the connection ends, with the reason.</summary>
        public event Action<string>? Disconnected;
        //An event lets the connection say "a frame arrived" without knowning who is listening.


        //Connecting, sending, and the keep-alive
        public async Task ConnectAsync(string host,CancellationToken ct = default)
        {
            if(_cts is not null)
            {
                throw new InvalidOperationException("Already connected");
            }
            await _link.ConnectAsync(host, ControlPorts, ct);
            Host = host;
            _cts = new CancellationTokenSource();

            //Send a keep-alive straight away: the firmware's 2s timer starts at the first text.
            await SendKeepAliveAsync(_cts.Token);

            _receiveTask = ReceiveLoopAsync(_cts.Token);
            _keepAliveTask = KeepAliveLoopAsync(_cts.Token);
        }

        public Task SendAsync(Frame frame)
        {
            if(_cts is null)
            {
                throw new InvalidOperationException("Connect first.");
            }
            return _link.SendBinaryAsync(frame.ToBytes(), _cts.Token);
        }

        //"{}" is harmless: the Arduino ignores it. Never send "ping": firmware 1.4.2 treats it as "app closed".
        private Task SendKeepAliveAsync(CancellationToken ct) => _link.SendTextAsync("{}", ct);

        private async Task KeepAliveLoopAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(KeepAliveInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                {
                    await SendKeepAliveAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Disconnected?.Invoke($"Keep-alive failed: {ex.Message}");
            }
        }

        //Receiving
        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            string reason = "The rover closed the connection.";
            try
            {
                await _link.ReceiveLoopAsync(OnBinary, OnText, ct);
            }
            catch (OperationCanceledException)
            {
                reason = "Disconnect.";
            }
            catch (Exception ex)
            {
                // Include inner exception details to help diagnose socket failures.
                reason = $"Connection lost: {ex}";
            }

            Disconnected?.Invoke(reason);
        }

        private void OnBinary(byte[] bytes)
        {
            //The rover's Wi-Fi bridge sometimes mangles a frame. Count it and move on
            if(Frame.TryParse(bytes, out var frame))
            {
                FramesReceived++;
                FrameReceived?.Invoke(frame);
            }
            else
            {
                FramesDropped++;
            }
        }

        private void OnText(string text)
        {
            //The hello message arrives twice; keep the first. Other text ("pong....") is ignored.
            if(Info is null && RoverInfo.TryParse(text) is { } info)
            {
                Info = info;
                InfoReceived?.Invoke(info);
            }
        }
        public async Task DisconnectAsync()
        {
            if(_cts is null)
            {
                return;
            }
            _cts.Cancel();
            await _link.CloseAsync();
            foreach (var task in new[] {_receiveTask, _keepAliveTask })
            {
                try 
                {  if (task is not null)
                    {
                        await task;
                    }
                }
                catch (Exception)
                {

                }
            }
            _cts.Dispose();
            _cts = null;
        }

        public async ValueTask DisposeAsync()
        {
            await DisconnectAsync();
            await _link.DisposeAsync();
        }
    }
}
