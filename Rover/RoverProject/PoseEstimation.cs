using RoverProject.Actuators;

namespace RoverProject;

/// <summary>Measured drive values for one rover; speeds describe each side at full power.</summary>
public sealed record RoverCalibration
{
    public RoverCalibration(
        double leftSpeedCmPerSecondAt100,
        double rightSpeedCmPerSecondAt100,
        double trackWidthCm)
    {
        if (!double.IsFinite(leftSpeedCmPerSecondAt100) || leftSpeedCmPerSecondAt100 <= 0)
            throw new ArgumentOutOfRangeException(nameof(leftSpeedCmPerSecondAt100));
        if (!double.IsFinite(rightSpeedCmPerSecondAt100) || rightSpeedCmPerSecondAt100 <= 0)
            throw new ArgumentOutOfRangeException(nameof(rightSpeedCmPerSecondAt100));
        if (!double.IsFinite(trackWidthCm) || trackWidthCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(trackWidthCm));

        LeftSpeedCmPerSecondAt100 = leftSpeedCmPerSecondAt100;
        RightSpeedCmPerSecondAt100 = rightSpeedCmPerSecondAt100;
        TrackWidthCm = trackWidthCm;
    }

    public double LeftSpeedCmPerSecondAt100 { get; }
    public double RightSpeedCmPerSecondAt100 { get; }
    public double TrackWidthCm { get; }
}

/// <summary>Estimated position in centimetres and heading in degrees, relative to the starting pose.</summary>
public sealed record RoverPose(double XCm, double YCm, double HeadingDegrees);

/// <summary>Converts a timed motor command into a calibrated differential-drive pose change.</summary>
internal sealed class PoseEstimator
{
    private readonly RoverCalibration _calibration;
    private double _xCm;
    private double _yCm;
    private double _headingRadians;

    public PoseEstimator(RoverCalibration calibration) => _calibration = calibration;

    public RoverPose Pose
    {
        get
        {
            double headingDegrees = (_headingRadians * 180 / Math.PI) % 360;
            if (headingDegrees < 0)
                headingDegrees += 360;
            return new RoverPose(_xCm, _yCm, headingDegrees);
        }
    }

    public void Apply(int leftPower, int rightPower, TimeSpan duration)
    {
        double seconds = duration.TotalSeconds;
        if (seconds <= 0)
            return;

        // Scale each measured full-power speed by command power; stalled motors contribute no motion.
        double leftSpeed = Math.Abs(leftPower) < DriveTrain.StallPower
            ? 0
            : _calibration.LeftSpeedCmPerSecondAt100 * leftPower / 100.0;
        double rightSpeed = Math.Abs(rightPower) < DriveTrain.StallPower
            ? 0
            : _calibration.RightSpeedCmPerSecondAt100 * rightPower / 100.0;
        double forwardSpeed = (leftSpeed + rightSpeed) / 2;
        double angularSpeed = (rightSpeed - leftSpeed) / _calibration.TrackWidthCm;
        double nextHeading = _headingRadians + angularSpeed * seconds;

        // Integrate the circular path for turns, or a straight line when both wheels match.
        if (Math.Abs(angularSpeed) < 1e-9)
        {
            _xCm += forwardSpeed * seconds * Math.Cos(_headingRadians);
            _yCm += forwardSpeed * seconds * Math.Sin(_headingRadians);
        }
        else
        {
            double radius = forwardSpeed / angularSpeed;
            _xCm += radius * (Math.Sin(nextHeading) - Math.Sin(_headingRadians));
            _yCm -= radius * (Math.Cos(nextHeading) - Math.Cos(_headingRadians));
        }

        _headingRadians = nextHeading;
    }
}
