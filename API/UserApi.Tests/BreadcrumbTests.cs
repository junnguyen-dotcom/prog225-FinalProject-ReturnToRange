using Microsoft.Extensions.Logging.Abstractions;
using RoverProject;
using System.Text.Json;
using UserApi.Api;

namespace UserApi.Tests;

public sealed class BreadcrumbTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"breadcrumbs-{Guid.NewGuid():N}");

    // Extension: crossing each metre uses the accumulated path, not distance from the origin.
    [Fact]
    public void AccumulatesOutboundDistanceAndCountsCrossings()
    {
        var tracker = new BreadcrumbDistanceTracker();
        tracker.Reset(new RoverPose(0, 0, 0));

        Assert.Equal(0, tracker.Observe(new RoverPose(60, 0, 0)));
        Assert.Equal(1, tracker.Observe(new RoverPose(60, 50, 90)));
        Assert.Equal(110, tracker.DistanceCm, 6);
        Assert.Equal(1, tracker.Observe(new RoverPose(60, -40, 270)));
        Assert.Equal(200, tracker.DistanceCm, 6);
    }

    // Extension: return movement is ignored and a new trip starts counting from home.
    [Fact]
    public void IgnoresReturnAndResetsAtHome()
    {
        var tracker = new BreadcrumbDistanceTracker();
        tracker.Reset(new RoverPose(0, 0, 0));
        tracker.Observe(new RoverPose(100, 0, 0));
        tracker.ObserveReturn(new RoverPose(20, 0, 180));

        Assert.Equal(0, tracker.Observe(new RoverPose(30, 0, 0)));
        Assert.Equal(110, tracker.DistanceCm, 6);
        tracker.Reset(new RoverPose(0, 0, 0));
        Assert.Equal(0, tracker.Observe(new RoverPose(99, 0, 0)));
        Assert.Equal(1, tracker.Observe(new RoverPose(100, 0, 0)));
    }

    // Extension: if a pose sample skips multiple metres, report each crossed boundary.
    [Fact]
    public void ReportsMultipleCrossings()
    {
        var tracker = new BreadcrumbDistanceTracker();
        tracker.Reset(new RoverPose(0, 0, 0));

        Assert.Equal(2, tracker.Observe(new RoverPose(250, 0, 0)));
    }

    // Extension: an unavailable camera must be reported, not counted as a saved photo.
    [Fact]
    public async Task MissingCameraIsReported()
    {
        await using var store = new BreadcrumbStore(_directory, NullLogger<BreadcrumbStore>.Instance);

        store.Capture("rover", null, new RoverPose(100, 0, 0), 100, 1);

        Assert.Equal(1, store.GetStatus("rover").MissedCount);
        Assert.NotNull(store.GetStatus("rover").LastError);
        Assert.Empty(store.List("rover"));
    }

    // Extension: image access checks the rover ID and survives recreating the store.
    [Fact]
    public async Task ListsOnlyMatchingRoverAndProtectsOtherImages()
    {
        Directory.CreateDirectory(_directory);
        Guid id = Guid.NewGuid();
        var item = new BreadcrumbStore.Breadcrumb(id, "rover-a", DateTimeOffset.UtcNow, 100, new RoverPose(100, 0, 0));
        string image = Path.Combine(_directory, $"{id:N}.jpg");
        string metadata = Path.Combine(_directory, $"{id:N}.json");
        await File.WriteAllBytesAsync(image, [1, 2, 3]);
        await File.WriteAllTextAsync(metadata, JsonSerializer.Serialize(item, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));

        await using var store = new BreadcrumbStore(_directory, NullLogger<BreadcrumbStore>.Instance);
        Assert.Equal(item, Assert.Single(store.List("ROVER-A")));
        Assert.Empty(store.List("rover-b"));
        Assert.Equal(image, store.GetImagePath("rover-a", id));
        Assert.Null(store.GetImagePath("rover-b", id));
    }

    public void Dispose()
    {
        if (!Directory.Exists(_directory))
            return;
        foreach (string file in Directory.EnumerateFiles(_directory))
            File.Delete(file);
        Directory.Delete(_directory);
    }
}
