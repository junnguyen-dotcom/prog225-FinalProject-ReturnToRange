using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    /// <summary>
    /// Walks through a telemetry frame entity by entity and hands each entity's data
    /// bytes to every sensor with that id. It knows nothing about ultrasonic, IR or batteries: it only talks to the Sensor base class.
    /// </summary>
    public class TelemetryDecoder
    {
        private readonly List<Sensor> _sensors;
        public TelemetryDecoder(IEnumerable<Sensor> sensors)
        {
            _sensors = sensors.ToList();
        }
        public IReadOnlyList<Sensor> Sensors => _sensors;
        ///<summary>Frames that held an entity no sensor knows, or were cut short.</summary>
        public int BadFrames { get; private set; }
        ///<summary>Matches Action;Frame;, so it can subscribe straight to RoverConnection.FrameReceived.</summary>
        public void Decode(Frame frame)
        {
            int i = 0;
            while(i< frame.Length)
            {
                byte id = frame[i];
                var owners = _sensors.Where(s => s.EntityId == id).ToList();

                //Without a sensor for this id we cannot know how long its data is, so stop.
                if(owners.Count ==0 || i + 1 + owners[0].DataLength > frame.Length)
                {
                    BadFrames++;
                    return;
                }

                byte[] data = new byte[owners[0].DataLength];
                for(int k = 0; k<data.Length; k++)
                {
                    data[k] = frame[i + 1 + k];
                }

                foreach(var sensor in owners) //both IR sensors share 0x82
                {
                    sensor.Update(data);
                }
                i += 1 + data.Length;
            }
           
        }
    }
}
