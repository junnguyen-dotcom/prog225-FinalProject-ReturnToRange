using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Actuators
{
    public class Buzzer : Actuator
    {
        bool _on;
        public Buzzer() : base("Buzzer", 0x06)
        {
        }

        public bool IsOn { get; private set; }

        public void Set(bool on)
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

        protected override void WriteData(List<byte> bytes)
            => bytes.Add(IsOn ? (byte)1 : (byte)0);

        public override string Describe()
            => IsOn ? "on" : "off";
    }

}
