using System;
using System.Collections.Generic;
using System.Text;

namespace RoverProject.Actuators
{
    /// <summary>
    /// The parent of every device we send commands to. An actuator owns one entity id, remembers the value it wants the rover to have,
    /// and writes that value as bytes.
    ///It never talks to the network itself: it only says what to send.
    /// </summary>
    public abstract class Actuator
    {
        protected Actuator(string name, byte entityId)
        {
            Name = name;
            EntityId = entityId;
        }

        public string Name { get; }
        ///<summary>The id byte in fornt of this actuator's data, e.g. 0x01 for the motors</summary>
        public byte EntityId { get; }

        ///<summary>Raised after the value really changes( setting the same value again does not count).</summary>
        public event Action<Actuator>? Changed;

        ///<summary>
        ///The id followed by the data bytes: this actuator's part of a frame's payload.
        ///The same steps for every actuator; only the data is different.
        ///</summary>
        public byte[] ToPayLoad()
        {
            var bytes = new List<byte> { EntityId };
            WriteData(bytes);
            return bytes.ToArray();
        }

        ///<summary>Add this actuator's data bytes (not the id).</summary>
        protected abstract void WriteData(List<byte> bytes);

        ///<summary>The current value in words, e.g. "L 50 R 50".</summary>
        public abstract string Describe();

        ///<summary>Subclasses call this when a value has changed.</summary>
        protected void OnChanged() => Changed?.Invoke(this);
        public override string ToString() => $"{Name,-12} {Describe()}";

        ///<summary>One frame that sets every actuator given, in one message</summary>
        public static Frame ToFrame(params Actuator[] actuators) =>
            new(actuators.SelectMany(a => a.ToPayLoad()).ToArray());
        
    }
}
