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
        //If the camera sends no bytes for five seconds, the stream is considered stalled.
        public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);

        //One HttpClient for every camera. No proxy: the rover is on the local network.
        //All Camera objects share this HTTP client
        private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,  //The stream never ends; StallTimeout guards it instead
        };

        private readonly object _lock = new(); //a lock used to protect shared image data when multiple threads access it.
        private byte[]? _latest;               //stores the lastest JPEG images as an array of bytes. ? means it can be null if no image has arrived. 
        private DateTimeOffset? _latestAt;     //stores the time the lastest image was received.
        private CancellationTokenSource? _cts; //Used to request that the camera's reading loop stop
        private Task? _readTask;               //Keeps track of the background task reading the video stream.
        public Camera(string url)    //Constructor
        {
            Url = url;
        }
        ///<summary>The address of the video stream, e.g. http://192.168.4.1:9000/mjpg.</summary>
        public static string UrlFor(string host) => $"http://{host}:9000/mjpg";
        public string Url { get; }
        //Lets other code read the camera URL. It is assigned in the constructor 
        
        public bool IsRunning => _readTask is { IsCompleted: false };    
        //Returns true when _readTask exists and has not completed.
        
        public int FramesReceived { get; private set; }
        //Counts received JPEG pictures. Other classes can read the value, but only Camera can change it.
        
        public string? LastError { get; private set; }
        //Stores the most recent camera error, or null if none has been recorded. 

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
                //The condition checks that both the picrure and its timestamp exist, if they do returns a copy and the timestamp.
        }

        //Start the camera
        public void Start()
        {
            if (IsRunning)
            {
                return;
                //IF the camera reading task is already running, do nothing.
            } 
            
            _cts?.Dispose(); //left over from a stream that ended on its own.

            //Dispose of an old cancellation source if one exists.
            LastError = null;
            
            //Clear the previous error before starting again
            _cts = new CancellationTokenSource();

            //Create a new way to cancel this camera session.
            _readTask = ReadLoopAsync(_cts.Token);
        }

        //Stop the camera
        public async Task StopAsync()
        {
            if (_cts is null)
            {
                return; //if there is no active cancellation source, there is nothing to stop
            }
            _cts.Cancel();
            //Request that the reading loop stops.
            
            try
            {
                if (_readTask is not null)
                {
                    await _readTask; //wait for the reading task to finish.
                }
            }
            catch (Exception)
            {
                //Ignores any exception from that wait.
            }
            
            _cts.Dispose();
            _cts = null;
            _readTask = null;
            //Release the cancellation source and clear the references.
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                //The stall timer is restarted every time bytes arrive
                //Create a second cancellation source linked to ct. It can stop the read when either the caller cancels or the stall timer expries.
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(StallTimeout);

                using var response = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);  //Connect to the camera. ResponseHeadersRead lets the program start reading the stream without waiting for the entire response.
                response.EnsureSuccessStatusCode();    //Throw an exception if the camera returned an unsuccessful HTTP status.
                await using Stream stream = await response.Content.ReadAsStreamAsync(stall.Token);   //Open the response body as a stream of bytes. await using asynchronously disposes it when finished.

                var splitter = new JpegFrameSplitter();   //splitter extracts complete JPEG pictures from incoming data.
                var buffer = new byte [16 * 1024];      //holds up to 16KB of bytes from each read.
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, stall.Token);
                    //Continuously read bytes from the camera. read is the number of bytes received in that operation.

                    if(read == 0)  //If the stream has ended, leave the loop
                    {
                        break;  //the camera closed the stream
                    } 
                    stall.CancelAfter(StallTimeout);  //Restart the 5 seconds stall timer because bytes just arrived.

                    foreach (byte[] jpeg in splitter.Push(buffer.AsSpan(0, read)))  //Pass only the newly received bytes to the splitter. It returns any complete JPEG images that can be assembled.
                    {
                        lock (_lock)
                        {
                            _latest = jpeg;
                            _latestAt = DateTimeOffset.UtcNow; 
                            //Store the new picture and the time it arrived. The lock protects both values from being read halfway through the update.
                        }
                        FramesReceived++;
                        FrameReceived?.Invoke(jpeg);
                        //Increase the picture count, then notify any subscribers. ?. means the event is invoked only if somebody subscribed.
                    }
                }
                LastError = "The camera closed the stream.";
                //If the loop ended because the camera closed the stream, record that message.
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
                    //If cancallation happened for another reason -- set aan error message.
            }
            catch (Exception ex)
            {
                LastError = $"Camera error: {ex.Message}";
                //Record other errors.
            }
        }
        ///<summary>
        ///Saves the next picture as a .jpg file in the folder and returns its path.
        ///Starts the camera if it is not running
        ///</summary>
        public async Task<string> SaveSnapshotAsync(string folder, TimeSpan? wait = null)
        {
            Start();  //Start the camera if needed. The method will eventually return the saved file's path.
            
            var picture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            //Create an object that will complete a task when the next picture arrives. RunContinuationsAsynchronously avoids running the waiting continuation directly inside the event callback.
            
            void OnFrame(byte[] jpeg) => picture.TrySetResult(jpeg);
            //Define a small local method that gives the received JPEG to picture. TrySetResult succeeds only if the task hasnt already compeleted.

            FrameReceived += OnFrame;   //Subscribe that method to the frame event.

            try
            {
                byte[] jpeg = await picture.Task.WaitAsync(wait ?? StallTimeout);     //wait for the next picture
                Directory.CreateDirectory(folder);                                    //Create the destination folder if necessary
                string path = Path.Combine(folder, $"rover-{DateTime.Now:yyyyMMdd-HHmmss-fff}.jpg");      //Build a filename containing the current date and time
                await File.WriteAllBytesAsync(path, jpeg);     
                return path;
                //Save the JPEG bytes to the file, then return its path.
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(LastError ?? "No picture arrived from the camera.");  //If no picture arrives in time, throw a timeput with the camera error if one exists.
            }
            finally
            {
                FrameReceived -= OnFrame;
                //Always unsubscribe the handler
            }
        }
        public async ValueTask DisposeAsync() => await StopAsync();  //When the camera is disposed, stop its reading task and clean up
    }
}
