using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Actuators
{
    /// <summary>
    /// The RGB light strip under the rover. Every LED shows the same colour.
    /// </summary>
    public class LightStrip : Actuator
    {
        public const byte Id = 0x02;
        public LightStrip() : base("Lights", Id) { }

        //Composition: a ligth strip HAS a colour, and the colour is its own small type.
        public RgbColor Color { get; private set; } = RgbColor.Off;
        public bool IsOn => Color != RgbColor.Off;
        public void SetColor(RgbColor color)
        {
            if (color == Color)
            {
                return;
            }
            Color = color;
            OnChanged();
        }
        public void SetColor(byte r, byte g, byte b) => SetColor(new RgbColor(r, g, b));
        public void TurnOff() => SetColor(RgbColor.Off);
        protected override void WriteData(List<byte> bytes)
        {
            bytes.Add(Color.R);
            bytes.Add(Color.G);
            bytes.Add(Color.B);
        }
        public override string Describe() => IsOn ? Color.ToString() : "off";
    }
}
