using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Sensors
{
    /// <summary>
    /// The parent of every sensor on the rover. A sensor owns one entity id in the 
    /// telemetry frame, knows how many data bytes follow that id, and turns those
    /// bytes into a reading. Each kind of sensor says HOW in its own Decode method.
    /// </summary>
    public abstract class Sensor
    {
        protected Sensor(string name, byte entityId)
        {
            Name = name;
            EntityId = entityId;
        }
        
        public string Name { get; }

        ///<summary>The id byte in front of this sensor's data, .e.g. 0x81 for the ultrasonic sensor.</summary>
        public byte EntityId { get; }

        ///<summary>How many data bytes follow the id.</summary>
        public abstract int DataLength { get; }

        ///<summary>When the last reading arrived, or null if none has yet.</summary>
        public DateTime? LastUpdated { get; private set; }

        public bool HasReading => LastUpdated is not null;

        ///<summary>Raised after every new reading.</summary>
        public event Action<Sensor>? Changed;

        ///<summary>
        ///Gives the sensor its data bytes (without the id). The same steps for every sensor:
        ///check the length, decode, stamp the time, tell the listeners.
        ///Only the decoding is different, so only that part is abstract.
        ///</summary>
        ///
        public void Update(byte[] data)
        {
            if(data.Length != DataLength)
            {
                throw new ArgumentException($"{Name} needs {DataLength} data byte(s), got {data.Length}.", nameof(data));
            }

            Decode(data);
            LastUpdated = DateTime.Now;
            Changed?.Invoke(this);
        }

        ///<summary>Turn the data bytes into this sensor's reading.</summary>
        protected abstract void Decode(byte[] data);

        ///<summary>aThe current reading in words, e.g. "111.5 cm"</summary>
        public abstract string Describe();

        public override string ToString() => $"{Name,-12} {(HasReading ? Describe() : "(no reading yet)")}";
        
    }
}
