using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    public enum Side {  Left, Right }
    /// <summary>
    /// One of the two infrared obstacle sensors at the front corners.
    /// Both share entity 0x82 and its one data byte: bit 1 = left, bit 0 = right.
    /// </summary>
    public class IrObstacleSensor : Sensor
    {
        public const byte Id = 0x82;
        public IrObstacleSensor(Side side) : base($"IR {side.ToString().ToLower()}", Id)
        {
            Side = side;
        }
        public Side Side { get; }
        public override int DataLength => 1;
        public bool ObstacleDetected { get; private set; }

        //Which bit of the shared byte belongs to this sensor.
        private byte Mask => Side == Side.Left ? (byte)0b10 : (byte)0b01;
        protected override void Decode(byte[] data)
        {
            ObstacleDetected = (data[0] & Mask) != 0;
        }
        public override string Describe() => ObstacleDetected ? "OBSTACLE" : "clear";
    }
}
