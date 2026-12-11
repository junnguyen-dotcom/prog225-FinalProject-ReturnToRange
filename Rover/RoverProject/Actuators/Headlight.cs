using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Actuators
{
    /// <summary>
    /// The white light beside the camera.
    /// </summary>
    public class Headlight : Actuator
    {
        public const byte Id = 0x04;
        public Headlight() : base("Headlight", Id) { }
        public bool IsOn { get; private set; }
        public void Set (bool on)
        {
            if (on == IsOn)
            {
                return;
            }
            IsOn = on;
            OnChanged();
        }
        public void TurnOn() => Set(true);
        public void TurnOff() => Set(false);
        public void Toggle() => Set(!IsOn);
        protected override void WriteData(List<byte> bytes) => bytes.Add(IsOn ? (byte)1 : (byte)0);
        public override string Describe() => IsOn ? "on" : "off";
    }
}
