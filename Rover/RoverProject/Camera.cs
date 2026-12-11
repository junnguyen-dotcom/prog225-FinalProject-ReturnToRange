using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using RoverProject.Provided;

namespace RoverProject
{
    /// <summary>
    /// The rover's camera. It reads the MJPEG video stream ONCE and hands every picture to everyone 
    /// who subsribes, because the real cameraserves only one viewer at a time.
    /// </summary>
    public sealed class Camera : IAsyncDisposable
    {
        ///<summary>If no bytes arrive for this long, the stream counts as stalled.</summary>
        public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);

        //One HttpClient for every camera. No proxy: the rover is on the local network.
        private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,  //The stream never ends; StallTimeout gaurds it instead
        };

        private readonly object _lock = new();
        private byte[]? _latest;
        private DateTimeOffset? _latestAt;
        private CancellationTokenSource? _cts;
        private Task? _readTask;
        public Camera(string url)
        {
            Url = url;
        }
        ///<summary>The address of the video stream, e.g. http://192.168.4.1:9000/mjpg.</summary>
        public static string UrlFor(string host) => $"http://{host}:9000/mjpg";
        public string Url { get; }
        public bool IsRunning => _readTask is { IsCompleted: false };
        public int FramesReceived { get; private set; }
        public string? LastError { get; private set; }

        ///<summary>Raised for every picture (a whole JPEG file). Runs on a background thread.</summary>
        public event Action<byte[]>? FrameReceived;
        ///<summary>A copy of the newest picture, or null if none has arrived.</summary>
        public byte[]? GetLatestFrame()
        {
            lock (_lock)
                return (byte[]?)_latest?.Clone();
        }

        // Extension: include the frame time so breadcrumb capture can reject stale pictures.
        public (byte[] Bytes, DateTimeOffset CapturedAt)? GetLatestTimedFrame()
        {
            lock (_lock)
                return _latest is not null && _latestAt is { } time
                    ? ((byte[])_latest.Clone(), time)
                    : null;
        }

        public void Start()
        {
            if (IsRunning)
            {
                return;
            }
            _cts?.Dispose(); //left over from a stream that ended on its own.
            LastError = null;
            _cts = new CancellationTokenSource();
            _readTask = ReadLoopAsync(_cts.Token);
        }

        public async Task StopAsync()
        {
            if (_cts is null)
            {
                return;
            }
            _cts.Cancel();
            try
            {
                if (_readTask is not null)
                {
                    await _readTask;
                }
            }
            catch (Exception)
            {

            }
            _cts.Dispose();
            _cts = null;
            _readTask = null;
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                //The stall timer is restarted every time bytes arrive
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(StallTimeout);

                using var response = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
                response.EnsureSuccessStatusCode();
                await using Stream stream = await response.Content.ReadAsStreamAsync(stall.Token);

                var splitter = new JpegFrameSplitter();
                var buffer = new byte [16 * 1024];
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, stall.Token);

                    if(read == 0)
                    {
                        break;  //the camera closed the stream
                    } 
                    stall.CancelAfter(StallTimeout);

                    foreach (byte[] jpeg in splitter.Push(buffer.AsSpan(0, read)))
                    {
                        lock (_lock)
                        {
                            _latest = jpeg;
                            _latestAt = DateTimeOffset.UtcNow;
                        }
                        FramesReceived++;
                        FrameReceived?.Invoke(jpeg);
                    }
                }
                LastError = "The camera closed the stream.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                //StopAsync was called: not an error
            }
            catch (OperationCanceledException)
            {
                LastError = FramesReceived == 0
                    ? "No video from the camera. Is another program or browser showing it?"
                    : "The camera stopped sending video.";
            }
            catch (Exception ex)
            {
                LastError = $"Camera error: {ex.Message}";
            }
        }
        ///<summary>
        ///Saves the next picture as a .jpg file in the folder and returns its path.
        ///Starts the camera if it is not running
        ///</summary>
        public async Task<string> SaveSnapshotAsync(string folder, TimeSpan? wait = null)
        {
            Start();
            var picture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFrame(byte[] jpeg) => picture.TrySetResult(jpeg);

            FrameReceived += OnFrame;

            try
            {
                byte[] jpeg = await picture.Task.WaitAsync(wait ?? StallTimeout);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, $"rover-{DateTime.Now:yyyyMMdd-HHmmss-fff}.jpg");
                await File.WriteAllBytesAsync(path, jpeg);
                return path;
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(LastError ?? "No picture arrived from the camera.");
            }
            finally
            {
                FrameReceived -= OnFrame;
            }
        }
        public async ValueTask DisposeAsync() => await StopAsync();
    }
}
