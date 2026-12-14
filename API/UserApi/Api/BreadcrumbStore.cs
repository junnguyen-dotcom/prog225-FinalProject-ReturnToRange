using System.Text.Json;
using System.Threading.Channels;
using RoverProject;

namespace UserApi.Api;

public sealed class BreadcrumbStore : IAsyncDisposable
{
    private readonly string _folder;
    private readonly ILogger<BreadcrumbStore> _logger;
    private readonly Channel<PendingCapture> _queue;
    private readonly Task _writer;
    private readonly object _statusLock = new();
    private readonly Dictionary<string, CaptureStatus> _status = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan MaxFrameAge = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public sealed record Breadcrumb(
        Guid Id, string RoverId, DateTimeOffset CapturedAt, double DistanceCm, RoverPose Pose);
    public sealed record CaptureStatus(long MissedCount, string? LastError);
    private sealed record PendingCapture(Breadcrumb Breadcrumb, byte[] Frame);

    public BreadcrumbStore(string folder, ILogger<BreadcrumbStore> logger)
    {
        _folder = folder;
        _logger = logger;
        // Extension: a bounded background queue prevents photo storage from delaying driving.
        _queue = Channel.CreateBounded<PendingCapture>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });
        _writer = WriteCapturesAsync();
    }

    // Extension: use only a recent frame at the crossing; never pretend a stale image is current.
    public void Capture(string roverId, Camera? camera, RoverPose pose, double distanceCm, long crossings)
    {
        if (crossings <= 0)
            return;
        // A single camera frame cannot reconstruct earlier crossings between pose samples.
        if (crossings > 1)
            Missed(roverId, crossings - 1, "Multiple metre boundaries passed between pose samples.");

        var frame = camera?.GetLatestTimedFrame();
        if (camera is null || !camera.IsRunning || frame is null ||
            DateTimeOffset.UtcNow - frame.Value.CapturedAt > MaxFrameAge)
        {
            Missed(roverId, 1, camera?.LastError ?? "No recent camera frame was available.");
            return;
        }

        var breadcrumb = new Breadcrumb(Guid.NewGuid(), roverId, frame.Value.CapturedAt, distanceCm, pose);
        if (!_queue.Writer.TryWrite(new PendingCapture(breadcrumb, frame.Value.Bytes)))
            Missed(roverId, 1, "The breadcrumb storage queue is full or shutting down.");
    }

    public CaptureStatus GetStatus(string roverId)
    {
        lock (_statusLock)
            return _status.TryGetValue(roverId, out var status) ? status : new CaptureStatus(0, null);
    }

    // Extension: only complete metadata files are listed, and pictures stay available after restart.
    public IReadOnlyList<Breadcrumb> List(string roverId)
    {
        if (!Directory.Exists(_folder))
            return Array.Empty<Breadcrumb>();

        return Directory.EnumerateFiles(_folder, "*.json")
            .Select(ReadMetadata)
            .Where(item => string.Equals(item.RoverId, roverId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.CapturedAt)
            .ToArray();
    }

    public string? GetImagePath(string roverId, Guid id)
    {
        string metadataPath = Path.Combine(_folder, $"{id:N}.json");
        if (!File.Exists(metadataPath))
            return null;
        Breadcrumb item = ReadMetadata(metadataPath);
        // Do not return an image belonging to another rover.
        return string.Equals(item.RoverId, roverId, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(_folder, $"{id:N}.jpg")
            : null;
    }

    private Breadcrumb ReadMetadata(string path)
    {
        Breadcrumb item = JsonSerializer.Deserialize<Breadcrumb>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"Invalid breadcrumb metadata: {Path.GetFileName(path)}.");
        if (item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.RoverId) || item.Pose is null ||
            !string.Equals(Path.GetFileNameWithoutExtension(path), item.Id.ToString("N"), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(_folder, $"{item.Id:N}.jpg")))
            throw new InvalidDataException($"Invalid breadcrumb metadata or missing image: {Path.GetFileName(path)}.");
        return item;
    }

    private async Task WriteCapturesAsync()
    {
        await foreach (PendingCapture capture in _queue.Reader.ReadAllAsync())
        {
            string imagePath = Path.Combine(_folder, $"{capture.Breadcrumb.Id:N}.jpg");
            string metadataPath = Path.Combine(_folder, $"{capture.Breadcrumb.Id:N}.json");
            string temporaryPath = metadataPath + ".tmp";
            try
            {
                Directory.CreateDirectory(_folder);
                await File.WriteAllBytesAsync(imagePath, capture.Frame);
                await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(capture.Breadcrumb, JsonOptions));
                // Publish metadata last so listing does not expose a partially written capture.
                File.Move(temporaryPath, metadataPath);
            }
            catch (IOException ex)
            {
                Missed(capture.Breadcrumb.RoverId, 1, $"Could not save breadcrumb: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Missed(capture.Breadcrumb.RoverId, 1, $"Could not save breadcrumb: {ex.Message}");
            }
        }
    }

    private void Missed(string roverId, long count, string error)
    {
        lock (_statusLock)
        {
            CaptureStatus previous = GetStatus(roverId);
            _status[roverId] = new CaptureStatus(previous.MissedCount + count, error);
        }
        _logger.LogWarning("Breadcrumb capture for rover {RoverId} missed {Count} picture(s): {Error}", roverId, count, error);
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _writer;
    }
}
