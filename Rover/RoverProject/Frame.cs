using System;
using System.Collections.Generic;
using System.Text;
using System.Diagnostics.CodeAnalysis;

namespace RoverProject
{
    /// <summary>
    /// One message in the rover's binary protocol:
    ///  [0xcA0, length, checksum, payload....., 0xA1]
    ///  The payload holds one or more entities, each an id byte followed by its data.
    /// </summary>
    public class Frame
    {
        public const byte StartByte = 0xA0;        //The beginning of a message 
        public const byte EndByte = 0xA1;          //Its end
        public const int MaxPayloadLength = 64;    //Limits the data portion to 64 bytes  

        private readonly byte[] _payload;    //stores the message's data. readonly prevents the field from being assigned a different array after construction
        //readonly is a modifier that makes a field assignable only during its declaration or inside the class constructor
        //preventing reassignment afterward
        //It ensures the field cannot be changed once object construction is complete.

        public Frame(byte[] payload) //an array with "byte" data type.
        {
            ArgumentNullException.ThrowIfNull(payload);   //Reject a null payload
            if(payload.Length == 0 || payload.Length > MaxPayloadLength)
            {
                throw new ArgumentException($"A payload must be 1 to {MaxPayloadLength} bytes.", nameof(payload));
            }
            //Reject an empty payload or one longer than 64 bytes.

            //Copy, so a caller who changes their array later cannot change this frame.
            _payload = (byte[])payload.Clone();
        }

       /// <summary>Number of payload bytes</summary>
       public int Length => _payload.Length;

        ///<summary>Read one payload byte: frame[0] is the first entity id.</summary>
        public byte this[int index] => _payload[index];

        ///<summary>A copy of the payload</summary>
        public byte[] GetPayload() => (byte[])_payload.Clone();

        ///<summary>XOR of every payload byte. The Arduino rejects a frame whose checksum is wrong.</summary>
        public byte Checksum
        {
            get
            {
                byte checksum = 0;
                foreach (byte b in _payload)
                {
                    checksum ^= b; //bitwise XOR assignment operator = checksum = checksum ^ b

                }
                return checksum;
            }
        }

        ///<summary>The bytes that go over the wire.</summary>
        public byte[] ToBytes()
        {
            var bytes = new byte[_payload.Length + 4]; //Create an array large enough for the payload plus four extra bytes: start. length, checksum, and end
            bytes[0] = StartByte;
            bytes[1] = (byte)_payload.Length;
            bytes[2] = Checksum;
            _payload.CopyTo(bytes, 3);
            bytes[^1] = EndByte;  //^1 means the last item
            return bytes;
        }

        ///<summary>
        ///Turns received bytes back into a frame. Returns false if they are not a whole frame.
        ///The checksum is NOT checked: the rover computes its checksum differently from the 
        ///one it expects from us, so a correct frame from the rover would fail the check.
        ///</summary>
        
        public static bool TryParse(byte[] bytes, [NotNullWhen(true)] out Frame? frame)
        {
            frame = null;
            if(bytes is null || bytes.Length < 5)
            {
                return false;
                //Reject null or a message too short
            }
            if (bytes[0] != StartByte || bytes[^1] != EndByte)
            {
                return false;
                //Reject a message without the expected start or end marker.
            }

            int length = bytes[1]; // Read the declared payload length from the second byte.
            if (length == 0 || length > MaxPayloadLength || bytes.Length != length + 4)
            {
                return false;
            }
            //Reject an empty or oversized payload, or a message whose actual size doesnt match the declared length

            frame = new Frame(bytes[3..^1]);
            return true;
        }

        ///<summary>Bytes as hex, e.g. "A0 02 05 04 01 A1".</summary>
        public static string ToHex(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
        //Convert each byte to a two-digit hexadecimal string, then join them with spaces.
        
        public override string ToString() => $"Frame[{Length}]: {ToHex(_payload)}";
        //When a frame is converted to text, display its payload length and payload bytes in hexadecimal.
    }

}
