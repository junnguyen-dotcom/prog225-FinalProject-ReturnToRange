namespace RoverProject.Tests;

public class TrailSimplifierTests
{
    // Requirement 8: empty and single-point trails remain unchanged.
    [Fact]
    public void EmptyAndSinglePointTrailsArePreserved()
    {
        RoverPose point = new(1, 2, 0);

        Assert.Empty(TrailSimplifier.Simplify(Array.Empty<RoverPose>()));
        Assert.Equal(new[] { point }, TrailSimplifier.Simplify(new[] { point }));
    }

    // Requirement 8: straight intermediate points are removed without modifying the input.
    [Fact]
    public void StraightTrailKeepsEndpoints()
    {
        RoverPose[] trail = [new(0, 0, 0), new(1, 1, 0), new(2, 2, 0), new(3, 3, 0)];
        RoverPose[] original = trail.ToArray();

        var simplified = TrailSimplifier.Simplify(trail);

        Assert.Equal(new[] { trail[0], trail[3] }, simplified);
        Assert.Equal(original, trail);
    }

    // Requirement 8: duplicate intermediate points can be removed while both endpoints remain.
    [Fact]
    public void DuplicatePointsAreSimplified()
    {
        RoverPose[] trail = [new(0, 0, 0), new(0, 0, 0), new(1, 0, 0), new(1, 0, 0)];

        Assert.Equal(new[] { trail[0], trail[3] }, TrailSimplifier.Simplify(trail));
    }

    // Requirement 8: even a small bend is preserved rather than cutting across it.
    [Fact]
    public void TurnsArePreserved()
    {
        RoverPose[] trail = [new(0, 0, 0), new(1, 0.001, 0), new(2, 0, 0)];

        Assert.Equal(trail, TrailSimplifier.Simplify(trail));
    }

    // Requirement 8: a reversal must remain in the trail even when the points are collinear.
    [Fact]
    public void ReversalsArePreserved()
    {
        RoverPose[] trail = [new(0, 0, 0), new(2, 0, 0), new(1, 0, 0)];

        Assert.Equal(trail, TrailSimplifier.Simplify(trail));
    }

    // Requirement 8: a change in heading is retained, even at the same position.
    [Fact]
    public void HeadingChangesArePreserved()
    {
        RoverPose[] trail = [new(0, 0, 0), new(0, 0, 90), new(1, 0, 90)];

        Assert.Equal(trail, TrailSimplifier.Simplify(trail));
    }
}
