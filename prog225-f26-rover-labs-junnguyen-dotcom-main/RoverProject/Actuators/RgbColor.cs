using System;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
namespace RoverProject.Actuators
{
    /// <summary>
    /// A colour as red, green and blue, each 0 to 255. A record struct: two colours with the same three numbers are equal
    /// and a colour cannot be changed once it is made.
    /// </summary>
    public readonly record struct RgbColor(byte R, byte G, byte B)
    {
        public static readonly RgbColor Off = new(0, 0, 0);
        public static readonly RgbColor White = new(255,255,255);
        public static readonly RgbColor Red = new(255, 0, 0);
        public static readonly RgbColor Green = new(0, 255, 0);
        public static readonly RgbColor Blue = new(0, 0, 255);
        public static readonly RgbColor Orange = new(255, 80, 0);
        private static readonly Dictionary<string, RgbColor> Named = new(StringComparer.OrdinalIgnoreCase)
        {
            ["off"] = Off,
            ["white"] = White,
            ["red"] = Red,
            ["green"] = Green,
            ["blue"] = Blue,
            ["orange"] = Orange
        };

        ///<summary>Reads a name ("red") or hex("#FF5000" or "ff5000").</summary>
        public static bool TryParse(string? text, out RgbColor color)
        {
            color = Off;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            if(Named.TryGetValue(text.Trim(), out color))
            {
                return true;
            }

            string hex = text.Trim().TrimStart('#');
            if(hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, null, out int value))
            {
                return false;
            }
            color = new RgbColor((byte)(value >> 16), (byte)(value >> 8), (byte)value);
            return true;
        }
        public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    }
}
