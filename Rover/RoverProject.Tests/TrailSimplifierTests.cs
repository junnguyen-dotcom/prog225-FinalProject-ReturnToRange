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

    // Requirements 4 and 8: remove travel that was retraced along the same line.
    [Fact]
    public void StraightReversalKeepsOnlyTheUnrepeatedPath()
    {
        RoverPose[] trail = [new(0, 0, 0), new(2, 0, 0), new(1, 0, 0)];

        Assert.Equal(new[] { trail[0], trail[2] }, TrailSimplifier.Simplify(trail));
    }

    // Requirements 4 and 8: an in-place turn does not prevent removing a retraced segment.
    [Fact]
    public void TurnaroundAndRetracedSegmentAreRemoved()
    {
        RoverPose[] trail =
        [
            new(0, 0, 0), new(4, 0, 0), new(4, 0, 90),
            new(4, 0, 180), new(1, 0, 180)
        ];

        Assert.Equal(new[] { trail[0], trail[4] }, TrailSimplifier.Simplify(trail));
        Assert.Equal(new[] { trail[0] }, TrailSimplifier.CreateReturnWaypoints(trail));
    }

    // Requirement 8: a return that bends away from the original segment keeps the turn.
    [Fact]
    public void TurnaroundWithABendIsPreserved()
    {
        RoverPose[] trail =
        [
            new(0, 0, 0), new(4, 0, 0), new(4, 0, 180),
            new(1, 0.001, 180)
        ];

        Assert.Equal(trail, TrailSimplifier.Simplify(trail));
    }

    // Requirement 8: preserve the final position when reversing beyond the starting point.
    [Fact]
    public void ReversalBeyondStartingPointKeepsBothEndpoints()
    {
        RoverPose[] trail = [new(0, 0, 0), new(2, 0, 0), new(-1, 0, 0)];

        Assert.Equal(new[] { trail[0], trail[2] }, TrailSimplifier.Simplify(trail));
    }

    // Requirement 8: a change in heading is retained, even at the same position.
    [Fact]
    public void HeadingChangesArePreserved()
    {
        RoverPose[] trail = [new(0, 0, 0), new(0, 0, 90), new(1, 0, 90)];

        Assert.Equal(trail, TrailSimplifier.Simplify(trail));
    }

    // Requirements 4 and 8: return waypoints follow the simplified trail in reverse.
    [Fact]
    public void ReturnWaypointsSimplifyStraightSegmentsAndPreserveTurns()
    {
        RoverPose[] trail =
        [
            new(0, 0, 0), new(1, 0, 0), new(2, 0, 0),
            new(2, 0, 90), new(2, 1, 90), new(2, 2, 90)
        ];
        RoverPose[] original = trail.ToArray();

        var waypoints = TrailSimplifier.CreateReturnWaypoints(trail);

        Assert.Equal(new[] { trail[3], trail[2], trail[0] }, waypoints);
        Assert.Equal(original, trail);
    }

    // Requirement 4: a trail with no previous point has nowhere to return.
    [Fact]
    public void ReturnWaypointsRequireAPreviousPoint()
    {
        Assert.Empty(TrailSimplifier.CreateReturnWaypoints(Array.Empty<RoverPose>()));
        Assert.Empty(TrailSimplifier.CreateReturnWaypoints(new[] { new RoverPose(0, 0, 0) }));
    }
}
