namespace RoverProject.Tests;

public class PoseEstimatorTests
{
    // Requirement 8: equal wheel speeds should move straight for the commanded duration.
    [Theory]
    [InlineData(50, 2, 20)]
    [InlineData(-50, 2, -20)]
    public void EqualWheelSpeedsMoveStraight(int power, double seconds, double expectedX)
    {
        var estimator = new PoseEstimator(new RoverCalibration(20, 20, 10));

        estimator.Apply(power, power, TimeSpan.FromSeconds(seconds));

        Assert.Equal(expectedX, estimator.Pose.XCm, 6);
        Assert.Equal(0, estimator.Pose.YCm, 6);
        Assert.Equal(0, estimator.Pose.HeadingDegrees, 6);
    }

    // Requirement 8: each wheel must use its own calibration before calculating motion.
    [Fact]
    public void DifferentCalibrationsCanProduceMatchingWheelSpeeds()
    {
        var estimator = new PoseEstimator(new RoverCalibration(20, 40, 10));

        estimator.Apply(100, 50, TimeSpan.FromSeconds(1));

        Assert.Equal(20, estimator.Pose.XCm, 6);
        Assert.Equal(0, estimator.Pose.YCm, 6);
        Assert.Equal(0, estimator.Pose.HeadingDegrees, 6);
    }

    // Requirement 8: one stationary wheel should produce a quarter-circle arc.
    [Fact]
    public void OneWheelMovingFollowsCircularArc()
    {
        var estimator = new PoseEstimator(new RoverCalibration(10, 10 * Math.PI, 20));

        estimator.Apply(0, 100, TimeSpan.FromSeconds(1));

        Assert.Equal(10, estimator.Pose.XCm, 6);
        Assert.Equal(10, estimator.Pose.YCm, 6);
        Assert.Equal(90, estimator.Pose.HeadingDegrees, 6);
    }

    // Requirement 8: turning in place changes heading, and the next command uses that heading.
    [Fact]
    public void TurnInPlaceChangesDirectionOfNextMovement()
    {
        var estimator = new PoseEstimator(new RoverCalibration(5 * Math.PI, 5 * Math.PI, 20));

        estimator.Apply(-100, 100, TimeSpan.FromSeconds(1));
        Assert.Equal(0, estimator.Pose.XCm, 6);
        Assert.Equal(0, estimator.Pose.YCm, 6);
        Assert.Equal(90, estimator.Pose.HeadingDegrees, 6);

        estimator.Apply(100, 100, TimeSpan.FromSeconds(1));
        Assert.Equal(0, estimator.Pose.XCm, 6);
        Assert.Equal(5 * Math.PI, estimator.Pose.YCm, 6);
        Assert.Equal(90, estimator.Pose.HeadingDegrees, 6);
    }

    // Requirement 8: clockwise headings are reported between zero and 360 degrees.
    [Fact]
    public void ClockwiseTurnNormalizesHeading()
    {
        var estimator = new PoseEstimator(new RoverCalibration(5 * Math.PI, 5 * Math.PI, 20));

        estimator.Apply(100, -100, TimeSpan.FromSeconds(1));

        Assert.Equal(0, estimator.Pose.XCm, 6);
        Assert.Equal(0, estimator.Pose.YCm, 6);
        Assert.Equal(270, estimator.Pose.HeadingDegrees, 6);
    }

    // Requirement 8: stalled motors and non-positive durations must not move the pose.
    [Fact]
    public void StalledMotorsAndNonPositiveDurationsDoNotMove()
    {
        var estimator = new PoseEstimator(new RoverCalibration(20, 20, 10));

        estimator.Apply(9, -9, TimeSpan.FromSeconds(1));
        estimator.Apply(100, 100, TimeSpan.Zero);
        estimator.Apply(100, 100, TimeSpan.FromSeconds(-1));

        Assert.Equal(new RoverPose(0, 0, 0), estimator.Pose);
    }
}
