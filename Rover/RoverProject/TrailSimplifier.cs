namespace RoverProject;

internal static class TrailSimplifier
{
    // Requirement 8: simplify a copy so the recorded trail and return behavior stay unchanged.
    public static IReadOnlyList<RoverPose> Simplify(IReadOnlyList<RoverPose> trail)
    {
        ArgumentNullException.ThrowIfNull(trail);

        var result = new List<RoverPose>();
        foreach (RoverPose point in trail)
        {
            // Requirement 8: remove a middle point only when it lies on the same straight segment.
            while (result.Count >= 2 && CanRemove(result[^2], result[^1], point))
                result.RemoveAt(result.Count - 1);
            result.Add(point);
        }

        return result;
    }

    private static bool CanRemove(RoverPose start, RoverPose middle, RoverPose end)
    {
        // Requirement 8: preserve heading changes, turns and reversals instead of cutting corners.
        if (start.HeadingDegrees != middle.HeadingDegrees ||
            middle.HeadingDegrees != end.HeadingDegrees)
            return false;

        double cross = (middle.XCm - start.XCm) * (end.YCm - start.YCm)
                     - (middle.YCm - start.YCm) * (end.XCm - start.XCm);

        return cross == 0
            && middle.XCm >= Math.Min(start.XCm, end.XCm)
            && middle.XCm <= Math.Max(start.XCm, end.XCm)
            && middle.YCm >= Math.Min(start.YCm, end.YCm)
            && middle.YCm <= Math.Max(start.YCm, end.YCm);
    }
}
