using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    /// <summary>
    /// The battery voltage. Entity 0x83, one data byte: volts = 6 + value / 100
    /// The rover runs on two lithium cells in series: about 8.4 V full, 6.6 V empty.
    /// </summary>
    public class BatteryMonitor : Sensor
    {
        public const byte Id = 0x83;
        public const double FullVolts = 8.4;
        public const double EmptyVolts = 6.6;
        public const int LowPercent = 20;
        public BatteryMonitor() : base("Battery", Id) { }
        public override int DataLength => 1;
        public double Volts { get; private set; }
        ///<summary>A rough charge estimate, 0 to 100.</summary>\
        public int Percent => (int)Math.Round(Math.Clamp((Volts - EmptyVolts) / (FullVolts - EmptyVolts) * 100, 0, 100));

        public bool IsLow => HasReading && Percent < LowPercent;
        protected override void Decode(byte[] data)
        {
            Volts = 6 + data[0] / 100.0;
        }
        public override string Describe() => $"{Volts:0.00} V ({Percent}%){(IsLow ? " LOW" : "")}";

    }
}
