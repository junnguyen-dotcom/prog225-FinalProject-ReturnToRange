using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace RoverProject
{
    /// <summary>
    /// The "hello" message the rover's camera board sends as text when you connect, e.g
    /// {"Name" : "Rover01", "Type":"GalaxyRVR", "Check":"SC", "video":"http://192.168.4.1:9000/mjpg"}
    /// </summary>
    
    //? mean nullable, Name can contain a string OR null, etc
    //A record is a class whose job is to hold data.
    public record class RoverInfo(string? Name, string? Type, string? Video) 
    {
        private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

        ///<summary> Returns null if the text is not a hello message.///</summary>
        public static RoverInfo? TryParse(string text)
        {
            if (!text.StartsWith('{'))
            {
                return null;
            }
            try
            {
                var info = JsonSerializer.Deserialize<RoverInfo>(text, Options); // Deserialize JSON into a RoverInfo
                return info?.Name is null ? null : info; // if info is not null, get Name; otherwise return null
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
