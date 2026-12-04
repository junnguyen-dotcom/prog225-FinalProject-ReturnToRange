using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    /// <summary>
    /// The ultrasonic distance sensor on the front of the rover.
    /// ENtity 0x81, two data bytes: milimetres, high byte first.
    /// </summary>
    public class UltrasonicSensor : Sensor
    {
        public const byte Id = 0x81;
        public UltrasonicSensor() : base("Ultrasonic", Id) { }
        public override int DataLength => 2;
        ///<summary>Distance to the nearest object in cm, or null when nothing is in range.</summary>
        
        public double? DistanceCm { get; private set; }
        protected override void Decode(byte[] data)
        {
            int mm = (data[0] << 8) | data[1];
            //Out of range, the firmware sends -1 x 10, which arrives as 0xFFF6.
            DistanceCm = mm >= 0xF000 ? null : mm / 10.0;
        }

        ///<summary>True when something is in range and closer than the given distance.</summary>
        public bool IsCloserThan(double cm) => DistanceCm is { } d && d < cm;
        public override string Describe() => DistanceCm is { } d ? $"{d:0.0} cm" : "out of range";
    }
}
