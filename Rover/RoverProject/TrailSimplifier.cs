namespace RoverProject;

public static class TrailSimplifier
{
    // Requirement 8: simplify a copy without changing the recorded trail.
    public static IReadOnlyList<RoverPose> Simplify(IReadOnlyList<RoverPose> trail)
    {
        ArgumentNullException.ThrowIfNull(trail);

        var result = new List<RoverPose>();
        foreach (RoverPose point in trail)
        {
            while (result.Count >= 2)
            {
                // Requirements 4 and 8: merge straight travel, including a reverse over the same line.
                if (CanRemove(result[^2], result[^1], point))
                {
                    result.RemoveAt(result.Count - 1);
                    continue;
                }

                // A turn in place can also be removed when the next movement retraces the incoming line.
                if (!TryRemoveTurnaround(result, point))
                    break;
            }
            result.Add(point);
        }

        return result;
    }

    // Requirements 4 and 8: retrace the simplified trail from the current point back to home.
    public static IReadOnlyList<RoverPose> CreateReturnWaypoints(IReadOnlyList<RoverPose> trail)
    {
        IReadOnlyList<RoverPose> simplified = Simplify(trail);
        return simplified.Take(Math.Max(0, simplified.Count - 1)).Reverse().ToArray();
    }

    private static bool CanRemove(RoverPose start, RoverPose middle, RoverPose end)
    {
        // Requirement 8: preserve heading changes and bends instead of cutting corners.
        if (start.HeadingDegrees != middle.HeadingDegrees ||
            middle.HeadingDegrees != end.HeadingDegrees)
            return false;

        return IsCollinear(start, middle, end);
    }

    private static bool TryRemoveTurnaround(List<RoverPose> result, RoverPose next)
    {
        RoverPose pivot = result[^1];
        if (SameLocation(pivot, next))
            return false;

        int pivotStart = result.Count - 1;
        while (pivotStart > 0 && SameLocation(result[pivotStart - 1], pivot))
            pivotStart--;

        if (pivotStart == 0)
            return false;

        RoverPose start = result[pivotStart - 1];
        double incomingX = pivot.XCm - start.XCm;
        double incomingY = pivot.YCm - start.YCm;
        double outgoingX = next.XCm - pivot.XCm;
        double outgoingY = next.YCm - pivot.YCm;
        // A negative dot product and collinearity together mean movement retraces the incoming line.
        if (incomingX * outgoingX + incomingY * outgoingY >= 0 ||
            !IsCollinear(start, pivot, next))
            return false;

        result.RemoveRange(pivotStart, result.Count - pivotStart);
        return true;
    }

    private static bool SameLocation(RoverPose first, RoverPose second) =>
        first.XCm == second.XCm && first.YCm == second.YCm;

    private static bool IsCollinear(RoverPose start, RoverPose middle, RoverPose end)
    {
        double first = (middle.XCm - start.XCm) * (end.YCm - start.YCm);
        double second = (middle.YCm - start.YCm) * (end.XCm - start.XCm);
        // Allow only rounding-scale differences, not a physical-distance shortcut.
        return Math.Abs(first - second) <= 1e-12 * (Math.Abs(first) + Math.Abs(second));
    }
}
