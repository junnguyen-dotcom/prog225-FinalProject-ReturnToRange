using RoverProject;

namespace UserApi.Api;

public sealed class BreadcrumbDistanceTracker
{
    private const double IntervalCm = 100;
    private RoverPose? _previous;
    private double _distanceCm;
    private long _crossedIntervals;

    public double DistanceCm => _distanceCm;

    // Extension: add the distance between pose samples and count each crossed metre.
    public long Observe(RoverPose pose)
    {
        if (_previous is { } previous)
        {
            double dx = pose.XCm - previous.XCm;
            double dy = pose.YCm - previous.YCm;
            _distanceCm += Math.Sqrt(dx * dx + dy * dy);
        }
        _previous = pose;

        // Compare whole metres reached now with those already reported.
        long intervals = (long)Math.Floor(_distanceCm / IntervalCm);
        long crossed = intervals - _crossedIntervals;
        _crossedIntervals = intervals;
        return crossed;
    }

    // Extension: ignore return movement without counting the jump after a takeover.
    public void ObserveReturn(RoverPose pose) => _previous = pose;

    // Extension: a successful return starts a new outbound distance from home.
    public void Reset(RoverPose home)
    {
        _previous = home;
        _distanceCm = 0;
        _crossedIntervals = 0;
    }
}
