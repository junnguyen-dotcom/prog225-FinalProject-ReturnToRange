using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Actuators
{
    /// <summary>
    /// The servo that tilts the camera.
    /// </summary>
    public class TiltServo : Actuator
    {
        public const byte Id = 0x03;
        public const int MinAngle = 0;
        public const int MaxAngle = 140;

        ///<summary>Where the firmware puts the camera when it starts or goes idle.</summary>
        public const int HomeAngle = 90;
        public TiltServo() : base("Camera tilt", Id) { }

        public int Angle { get; private set; } = HomeAngle;
        public void TiltTo(int angle)
        {
            angle = Math.Clamp(angle, MinAngle, MaxAngle);
            if(angle == Angle)
            {
                return;
            }
            Angle = angle;
            OnChanged();
        }

        public void TiltBy(int degrees) => TiltTo(Angle + degrees);
        public void Home() => TiltTo(HomeAngle);
        protected override void WriteData(List<byte> bytes) => bytes.Add((byte)Angle);
        public override string Describe() => $"{Angle} deg";
    }
}
