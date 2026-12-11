using System;
using System.IO;
using System.Text;

namespace MscCoop.Net
{
    /// <summary>
    /// Little-endian writer over a memory stream. One instance is reused for
    /// every outgoing packet to avoid per-frame allocations.
    /// </summary>
    internal sealed class NetWriter : IDisposable
    {
        private readonly MemoryStream stream;
        private readonly BinaryWriter writer;

        public NetWriter(int capacity = Protocol.MaxPacketBytes)
        {
            stream = new MemoryStream(capacity);
            writer = new BinaryWriter(stream, Encoding.UTF8);
        }

        public int Length { get { return (int)stream.Position; } }

        public void Reset()
        {
            stream.Position = 0;
            stream.SetLength(0);
        }

        public void WriteByte(byte value) { writer.Write(value); }
        public void WriteSByte(sbyte value) { writer.Write(value); }
        public void WriteBool(bool value) { writer.Write(value); }
        public void WriteShort(short value) { writer.Write(value); }
        public void WriteUShort(ushort value) { writer.Write(value); }
        public void WriteInt(int value) { writer.Write(value); }
        public void WriteUInt(uint value) { writer.Write(value); }
        public void WriteLong(long value) { writer.Write(value); }
        public void WriteULong(ulong value) { writer.Write(value); }
        public void WriteFloat(float value) { writer.Write(value); }
        /// <summary>
        /// Length-prefixed UTF-8 (length in bytes, not chars). BinaryWriter's
        /// own string format uses a 7-bit-encoded length and is easy to get
        /// wrong across runtimes, so we write the prefix ourselves.
        /// </summary>
        public void WriteString(string value)
        {
            string text = value ?? string.Empty;
            int count = Encoding.UTF8.GetByteCount(text);
            if (count > 65535)
            {
                text = text.Substring(0, 65535);
                count = Encoding.UTF8.GetByteCount(text);
            }
            writer.Write((ushort)count);
            writer.Write(Encoding.UTF8.GetBytes(text));
        }
        public void WriteBytes(byte[] value) { writer.Write(value); }

        /// <summary>Compact vector: three floats.</summary>
        public void WriteVector(UnityEngine.Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        /// <summary>Compact rotation: quaternion as four floats.</summary>
        public void WriteQuaternion(UnityEngine.Quaternion value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
            writer.Write(value.w);
        }

        /// <summary>Compressed world position for frequent updates (0.01 m precision).</summary>
        public void WritePosition(UnityEngine.Vector3 value)
        {
            writer.Write((short)Clamp(value.x * 100f, -32768f, 32767f));
            writer.Write((short)Clamp(value.y * 100f, -32768f, 32767f));
            writer.Write((short)Clamp(value.z * 100f, -32768f, 32767f));
        }

        /// <summary>Compressed rotation for frequent updates (yaw/pitch in 0.5 deg steps).</summary>
        public void WriteRotation(UnityEngine.Quaternion value)
        {
            UnityEngine.Vector3 euler = value.eulerAngles;
            writer.Write((short)(ClampAngle(euler.x) * 2f));
            writer.Write((short)(ClampAngle(euler.y) * 2f));
            writer.Write((short)(ClampAngle(euler.z) * 2f));
        }

        public byte[] ToArray()
        {
            return stream.ToArray();
        }

        public void Dispose()
        {
            // BinaryWriter.Dispose is explicit on .NET 2.0; flush then close
            // the stream directly.
            writer.Flush();
            stream.Dispose();
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static float ClampAngle(float value)
        {
            value = value % 360f;
            if (value < 0f) value += 360f;
            return value;
        }
    }

    /// <summary>
    /// Little-endian reader. Every call validates the remaining length and
    /// throws a protocol exception rather than reading garbage.
    /// </summary>
    internal sealed class NetReader
    {
        private readonly byte[] data;
        private readonly int length;
        private int offset;

        public NetReader(byte[] data, int length)
        {
            if (data == null) throw new ArgumentNullException("data");
            this.data = data;
            this.length = length < 0 ? data.Length : Math.Min(length, data.Length);
        }

        public int Remaining { get { return length - offset; } }
        public int Offset { get { return offset; } }
        public int Length { get { return length; } }

        private void Need(int count)
        {
            if (count < 0 || offset + count > length)
                throw new ProtocolException("packet truncated: need " + count + " bytes, have " + Remaining);
        }

        public byte ReadByte() { Need(1); return data[offset++]; }
        public sbyte ReadSByte() { Need(1); return (sbyte)data[offset++]; }
        public bool ReadBool() { return ReadByte() != 0; }

        public ushort ReadUShort()
        {
            Need(2);
            ushort value = (ushort)(data[offset] | (data[offset + 1] << 8));
            offset += 2;
            return value;
        }

        public short ReadShort() { return (short)ReadUShort(); }

        public uint ReadUInt()
        {
            Need(4);
            uint value = (uint)(data[offset]
                | (data[offset + 1] << 8)
                | (data[offset + 2] << 16)
                | (data[offset + 3] << 24));
            offset += 4;
            return value;
        }

        public int ReadInt() { return (int)ReadUInt(); }

        public ulong ReadULong()
        {
            ulong low = ReadUInt();
            ulong high = ReadUInt();
            return low | (high << 32);
        }

        public long ReadLong() { return (long)ReadULong(); }

        public float ReadFloat()
        {
            Need(4);
            float value = BitConverter.ToSingle(data, offset);
            offset += 4;
            return value;
        }

        public string ReadString()
        {
            ushort count = ReadUShort();
            Need(count);
            string value = Encoding.UTF8.GetString(data, offset, count);
            offset += count;
            return value;
        }

        public UnityEngine.Vector3 ReadVector()
        {
            UnityEngine.Vector3 value;
            value.x = ReadFloat();
            value.y = ReadFloat();
            value.z = ReadFloat();
            return value;
        }

        public UnityEngine.Quaternion ReadQuaternion()
        {
            UnityEngine.Quaternion value;
            value.x = ReadFloat();
            value.y = ReadFloat();
            value.z = ReadFloat();
            value.w = ReadFloat();
            return value;
        }

        public UnityEngine.Vector3 ReadPosition()
        {
            UnityEngine.Vector3 value;
            value.x = ReadShort() / 100f;
            value.y = ReadShort() / 100f;
            value.z = ReadShort() / 100f;
            return value;
        }

        public UnityEngine.Quaternion ReadRotation()
        {
            short x = ReadShort();
            short y = ReadShort();
            short z = ReadShort();
            return UnityEngine.Quaternion.Euler(x / 2f, y / 2f, z / 2f);
        }

        public byte[] ReadBytes(int count)
        {
            Need(count);
            byte[] result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            offset += count;
            return result;
        }

        public void Skip(int count)
        {
            Need(count);
            offset += count;
        }
    }

    /// <summary>
    /// Thrown when a packet cannot be parsed. The transport catches it and
    /// drops the packet.
    /// </summary>
    internal sealed class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message) { }
    }
}
