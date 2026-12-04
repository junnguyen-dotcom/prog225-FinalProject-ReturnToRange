using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace RoverProject.Actuators
{
    /// <summary>
    /// The two drive motors. The three wheels on each side move together, so the rover steers like a tank:
    /// both sides forward goes straight, opposite directions spin it.
    /// </summary>
    public class DriveTrain : Actuator
    {
        public const byte Id = 0x01;
        public const int MaxPower = 100;

        ///<summary>Below about 10% the gearmotors cannot turn the wheels; they only hum.</summary>
        public const int StallPower = 10;
        public DriveTrain() : base("Drive", Id) { }

        //Private setters: the only way in is Drive(), and Drive() always clamps
        public int Left { get; private set; }
        public int Right { get; private set; }
        public bool IsMoving => Left != 0 || Right != 0;

        ///<summary>Set both sides, each -100 (full reverse) to 100(full forward).Out-of-range values are clamped.</summary>
        public void Drive(int left, int right)
        {
            left = Math.Clamp(left, -MaxPower, MaxPower);
            right = Math.Clamp(right, -MaxPower, MaxPower);
            if (left == Left && right == Right)
            {
                return;
            }
            Left = left;
            Right = right;
            OnChanged();
        }
        public void Forward(int power) => Drive(power, power);
        public void Backward(int power) => Drive(-power, -power);
        //public void Backward (int power) 
        //{
        //   Drive(-power,-power);
        //}

        ///<summary> Turn on the spot. Positive power turns right (clockwise seen from above).</summary>
        public void Spin(int power) => Drive(power, -power);

        public void Stop() => Drive(0, 0);
        protected override void WriteData(List<byte> bytes)
        {
            //The rover reads each value as a signed byte (int8): -1 travels as 0xFF.
            //Casting to sbyte first keeps the sign; casting that to byte keeps the bits.
            bytes.Add((byte)(sbyte)Left);
            bytes.Add((byte)(sbyte)Right);
        }
        public override string Describe() => IsMoving ? $"L {Left} R {Right}" : "stopped";
        
    }
}
