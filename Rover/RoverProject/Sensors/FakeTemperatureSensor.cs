using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    public class FakeTemperatureSensor : Sensor
    {
        public int Temperature { get; private set; }
        public override int DataLength => 1;
        public FakeTemperatureSensor() : base("Fake Temperature", 0x84)
        {
            
        }
        public override string Describe()
        {
            return $"{Temperature}°C";
        }

        protected override void Decode(byte[] data)
        {
            Temperature = data[0];
        }
    }
    
}
