using RoverProject.Actuators;

namespace RoverProject;

/// <summary>Measured drive values for one rover; speeds describe each side at full power.</summary>
//A record that holds measurements used to estimate movement. sealed means another class cant inherit from it.
public sealed record RoverCalibration
{ 
//Left and right speed at 100% power in cm/second, track width in cm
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
            //Check if the values are valid, positive number, if not, throws an error.
            
        LeftSpeedCmPerSecondAt100 = leftSpeedCmPerSecondAt100;
        RightSpeedCmPerSecondAt100 = rightSpeedCmPerSecondAt100;
        TrackWidthCm = trackWidthCm;
        //Store the validated measurements.
    }

    public double LeftSpeedCmPerSecondAt100 { get; }
    public double RightSpeedCmPerSecondAt100 { get; }
    public double TrackWidthCm { get; }
    //Let other code read the measurements after the obejct is created.
}

/// <summary>Estimated position in centimetres and heading in degrees, relative to the starting pose.</summary>
public sealed record RoverPose(double XCm, double YCm, double HeadingDegrees); //X asix, Y axis, and direction the rover is facing.

/// <summary>Converts a timed motor command into a calibrated differential-drive pose change.</summary>
//The estimator is available inside its assembly but isnt exposed publicly.
//The internal keyword is an access modifier that restrics access to a type or its members only within the same assembly
internal sealed class PoseEstimator
{
    private readonly RoverCalibration _calibration;   //_calibration holds the speed and width measurements.
    private double _xCm;          //store the estimated position
    private double _yCm; 
    private double _headingRadians;   //stores the estimated direction in radians.

    public PoseEstimator(RoverCalibration calibration) => _calibration = calibration;  //store the calibration to use in later calculation

    public RoverPose Pose
    {
        get
        {
            double headingDegrees = (_headingRadians * 180 / Math.PI) % 360; //Converts the heading from radians to degrees. % 360 keeps it within one full rotation, although it can still be negative
            if (headingDegrees < 0)
                headingDegrees += 360;
            return new RoverPose(_xCm, _yCm, headingDegrees); //return a new RoverPose containing the current estimate.
        }
    }

    //Apply a motor command, estimates how a motor command changes the pose. Takes left, right power and how long the command ran
    public void Apply(int leftPower, int rightPower, TimeSpan duration)
    {
        double seconds = duration.TotalSeconds;
        if (seconds <= 0)
            return;
        //A command with no esplapsed time doesnt change the estimate.

        // Scale each measured full-power speed by command power; stalled motors contribute no motion.
        double leftSpeed = Math.Abs(leftPower) < DriveTrain.StallPower
            ? 0
            : _calibration.LeftSpeedCmPerSecondAt100 * leftPower / 100.0;
        double rightSpeed = Math.Abs(rightPower) < DriveTrain.StallPower
            ? 0
            : _calibration.RightSpeedCmPerSecondAt100 * rightPower / 100.0;
        //If the absolute power is below StallPower. Estimate speed as zero.
        //Otherwise, scale the calibrated full power speed by the commanded power.
        
        double forwardSpeed = (leftSpeed + rightSpeed) / 2;   //Estimate the rover's forwatd speed by avaraging the two side speeds.
        double angularSpeed = (rightSpeed - leftSpeed) / _calibration.TrackWidthCm;    //Estimate how quickly the rover turns.
        double nextHeading = _headingRadians + angularSpeed * seconds;    //Calculate the heading at the end of the command. 

        // Integrate the circular path for turns, or a straight line when both wheels match.
        if (Math.Abs(angularSpeed) < 1e-9)
        {
            _xCm += forwardSpeed * seconds * Math.Cos(_headingRadians);
            _yCm += forwardSpeed * seconds * Math.Sin(_headingRadians);
            //Calculate the traveled distance and split it between the X and Y directions according to the current heading.
        }
        else
        {
            double radius = forwardSpeed / angularSpeed;
            _xCm += radius * (Math.Sin(nextHeading) - Math.Sin(_headingRadians));
            _yCm -= radius * (Math.Cos(nextHeading) - Math.Cos(_headingRadians));
            //Calculate how far the rover moved along each axis while turning.
        }

        _headingRadians = nextHeading; 
        //Store the new estimated heading for the next command.
    }
}
