using System;
using System.Text;
using MscCoop.Net;

namespace MscCoop.Game
{
    /// <summary>Value kinds carried by the story/progress sync.</summary>
    internal enum ProgressKind : byte
    {
        Bool = 0,
        Int = 1,
        Float = 2,
        String = 3,
    }

    /// <summary>
    /// One PlayMaker global variable, flattened for the wire.
    ///
    /// MSC keeps its story state in PlayMaker *global* variables: quest flags
    /// ("HasLicense", "UncleAlive", ...), purchase counters, unlock bits and
    /// the money float all live there. Replaying that table from the host is
    /// what makes the plot progress together instead of each player living in
    /// their own timeline.
    ///
    /// Only scalar kinds are carried. Vector/colour/object globals describe
    /// presentation or scene references, not progress, and cannot be replayed
    /// meaningfully on a machine that has different object instances.
    /// </summary>
    internal struct ProgressValue
    {
        public string Name;
        public ProgressKind Kind;
        public bool BoolValue;
        public int IntValue;
        public float FloatValue;
        public string StringValue;

        public static ProgressValue Bool(string name, bool value)
        {
            return new ProgressValue { Name = name, Kind = ProgressKind.Bool, BoolValue = value };
        }

        public static ProgressValue Int(string name, int value)
        {
            return new ProgressValue { Name = name, Kind = ProgressKind.Int, IntValue = value };
        }

        public static ProgressValue Float(string name, float value)
        {
            return new ProgressValue { Name = name, Kind = ProgressKind.Float, FloatValue = value };
        }

        public static ProgressValue Text(string name, string value)
        {
            return new ProgressValue { Name = name, Kind = ProgressKind.String, StringValue = value ?? string.Empty };
        }

        /// <summary>Value equality, used for delta detection.</summary>
        public bool SameAs(ProgressValue other)
        {
            if (Kind != other.Kind || !string.Equals(Name, other.Name, StringComparison.Ordinal))
                return false;
            switch (Kind)
            {
                case ProgressKind.Bool: return BoolValue == other.BoolValue;
                case ProgressKind.Int: return IntValue == other.IntValue;
                case ProgressKind.Float: return FloatValue.Equals(other.FloatValue);
                case ProgressKind.String: return string.Equals(StringValue, other.StringValue, StringComparison.Ordinal);
                default: return false;
            }
        }

        public override string ToString()
        {
            switch (Kind)
            {
                case ProgressKind.Bool: return Name + "=" + BoolValue;
                case ProgressKind.Int: return Name + "=" + IntValue;
                case ProgressKind.Float: return Name + "=" + FloatValue.ToString("0.###");
                case ProgressKind.String: return Name + "=\"" + StringValue + "\"";
                default: return Name + "=?";
            }
        }
    }

    /// <summary>
    /// Wire format for progress values. Kept separate from ProgressSync so the
    /// layout can be unit-tested without PlayMaker or the game running.
    ///
    ///   string name | byte kind | payload
    ///
    /// Payload: bool -> 1 byte, int -> 4 bytes, float -> 4 bytes, string -> string.
    /// </summary>
    internal static class ProgressCodec
    {
        /// <summary>UTF-8 byte length of the name, without writing it.</summary>
        public static int NameBytes(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0;
            return Encoding.UTF8.GetByteCount(name);
        }

        /// <summary>
        /// Bytes a value occupies on the wire, including its name and kind.
        /// Used to pack as many values as possible into one packet.
        /// </summary>
        public static int SizeOf(ProgressValue value)
        {
            int size = 2 + NameBytes(value.Name) + 1;
            switch (value.Kind)
            {
                case ProgressKind.Bool: return size + 1;
                case ProgressKind.Int: return size + 4;
                case ProgressKind.Float: return size + 4;
                case ProgressKind.String:
                    return size + 2 + Encoding.UTF8.GetByteCount(value.StringValue ?? string.Empty);
                default: return size;
            }
        }

        public static void Write(NetWriter writer, ProgressValue value)
        {
            writer.WriteString(value.Name);
            writer.WriteByte((byte)value.Kind);
            switch (value.Kind)
            {
                case ProgressKind.Bool:
                    writer.WriteBool(value.BoolValue);
                    break;
                case ProgressKind.Int:
                    writer.WriteInt(value.IntValue);
                    break;
                case ProgressKind.Float:
                    writer.WriteFloat(value.FloatValue);
                    break;
                case ProgressKind.String:
                    writer.WriteString(value.StringValue ?? string.Empty);
                    break;
                default:
                    throw new ProtocolException("unknown progress kind " + (byte)value.Kind);
            }
        }

        public static ProgressValue Read(NetReader reader)
        {
            string name = reader.ReadString();
            ProgressKind kind = (ProgressKind)reader.ReadByte();
            switch (kind)
            {
                case ProgressKind.Bool:
                    return ProgressValue.Bool(name, reader.ReadBool());
                case ProgressKind.Int:
                    return ProgressValue.Int(name, reader.ReadInt());
                case ProgressKind.Float:
                    return ProgressValue.Float(name, reader.ReadFloat());
                case ProgressKind.String:
                    return ProgressValue.Text(name, reader.ReadString());
                default:
                    throw new ProtocolException("unknown progress kind " + (byte)kind);
            }
        }
    }
}
