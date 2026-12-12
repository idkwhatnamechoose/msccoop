using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Host-authoritative story/progress sync.
    ///
    /// My Summer Car keeps its plot on PlayMaker *global* variables: quest
    /// flags, purchase counters, unlock bits, the death counter and the money
    /// float. If two players only share object positions, each still lives in
    /// their own story - one has the license, the other does not; one bought
    /// the GT grille, the other did not.
    ///
    /// So the host samples the globals every second, keeps a shadow copy of
    /// what it has already published, and broadcasts only the values that
    /// changed. A joining client gets the whole table at once, which is also
    /// how a client that just loaded a provided save catches up.
    ///
    /// Only scalars are carried (see ProgressValue). Objects, vectors and
    /// materials are scene references and never leave the machine.
    ///
    /// Reflection is used for enumeration because the shipped PlayMaker build
    /// exposes its variable lists as public fields with no stable accessor;
    /// the concrete FsmBool/FsmInt/... lookups stay the same calls the rest of
    /// the mod already makes.
    /// </summary>
    internal sealed class ProgressSync
    {
        /// <summary>
        /// Globals driven by other subsystems. Time is steered smoothly by
        /// WorldSync and the clock must not be snapped by a progress packet,
        /// so those names are skipped here.
        /// </summary>
        private static readonly string[] OwnedByOtherSync =
        {
            "PlayerMoney",   // WorldSync sends it on its own cadence
        };

        private readonly CoopNet net;
        private readonly NetWriter writer = new NetWriter(2048);

        private Session session;

        private readonly Dictionary<string, ProgressValue> shadow =
            new Dictionary<string, ProgressValue>(StringComparer.Ordinal);
        private readonly List<ProgressValue> snapshotBuffer = new List<ProgressValue>();

        private float nextScan;
        private int appliedRemote;
        private int lastSentCount;

        public ProgressSync(CoopNet net)
        {
            this.net = net;
        }

        public void AttachSession(Session newSession)
        {
            session = newSession;
            shadow.Clear();
        }

        public void Reset()
        {
            shadow.Clear();
            snapshotBuffer.Clear();
            // PlayMaker globals survive a scene load, so the FSM reference does
            // too; only the bookkeeping is dropped. Rebinding is harmless.
            nextScan = 0f;
            appliedRemote = 0;
            lastSentCount = 0;
        }

        public int TrackedCount { get { return shadow.Count; } }
        public int AppliedCount { get { return appliedRemote; } }

        /// <summary>
        /// PlayMaker's global variable table. FsmVariables.GlobalVariables is
        /// the static gate MSCLoader itself uses; PlayMakerGlobals.Instance is
        /// absent on some PlayMaker builds, so that one would crash at load.
        /// </summary>
        private FsmVariables Globals()
        {
            return FsmVariables.GlobalVariables;
        }

        // ------------------------------------------------------------------ tick

        public void Tick(float now)
        {
            if (session == null || !session.IsConnected)
                return;
            if (!session.IsHost)
                return; // clients only ever apply what the host publishes
            if (now < nextScan)
                return;
            nextScan = now + Protocol.ProgressScanSeconds;

            FsmVariables globals = Globals();
            if (globals == null)
                return;
            List<ProgressValue> values = Collect(globals);
            if (values.Count == 0)
                return;

            List<ProgressValue> changed = new List<ProgressValue>();
            for (int i = 0; i < values.Count; i++)
            {
                ProgressValue value = values[i];
                ProgressValue previous;
                if (shadow.TryGetValue(value.Name, out previous) && previous.SameAs(value))
                    continue;
                shadow[value.Name] = value;
                changed.Add(value);
            }

            if (changed.Count == 0)
                return;

            lastSentCount = changed.Count;
            SendValues(changed, delegate(byte[] payload, int length)
            {
                session.Broadcast(payload, length, false);
            });
            CoopLog.Debug("Progress: published " + changed.Count + " changed global(s)");
        }

        /// <summary>
        /// Sends the whole table to one peer. Called when somebody joins and
        /// when a client asks again after loading the provided save.
        /// </summary>
        public void SendSnapshot(ulong steamId)
        {
            if (session == null || !session.IsConnected || !session.IsHost)
                return;
            FsmVariables globals = Globals();
            if (globals == null)
                return;

            snapshotBuffer.Clear();
            List<ProgressValue> values = Collect(globals);
            for (int i = 0; i < values.Count; i++)
                shadow[values[i].Name] = values[i];
            lastSentCount = values.Count;
            SendValues(values, delegate(byte[] payload, int length)
            {
                session.SendDirect(steamId, payload, length, true);
            });
            CoopLog.Info("Progress: sent " + values.Count + " global(s) to " + steamId + ".");
        }

        private void SendValues(List<ProgressValue> values, Action<byte[], int> send)
        {
            int index = 0;
            while (index < values.Count)
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.ProgressSnapshot);
                int countOffset = writer.Length;
                writer.WriteUShort(0);

                int count = 0;
                // Leave room for a chunk header even when names are long.
                while (index < values.Count && count < Protocol.ProgressValuesPerPacket &&
                       writer.Length + ProgressCodec.SizeOf(values[index]) < Protocol.MaxPacketBytes - 8)
                {
                    ProgressCodec.Write(writer, values[index]);
                    index++;
                    count++;
                }

                if (count == 0)
                {
                    // A single value that cannot fit on its own is a mod with an
                    // absurd variable name; skip it instead of spinning.
                    index++;
                    continue;
                }

                byte[] payload = writer.ToArray();
                payload[countOffset] = (byte)(count & 0xFF);
                payload[countOffset + 1] = (byte)(count >> 8);
                send(payload, payload.Length);
            }
        }

        // --------------------------------------------------------------- inbound

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            if (type == PacketType.ProgressRequest)
            {
                if (session != null && session.IsHost)
                    SendSnapshot(origin);
                return true;
            }

            if (type == PacketType.ProgressSnapshot)
            {
                if (session != null && session.IsHost)
                    return true; // never let a client rewrite the host's story
                Apply(reader);
                return true;
            }

            return false;
        }

        private void Apply(NetReader reader)
        {
            FsmVariables globals = Globals();
            if (globals == null)
                return;

            ushort count = reader.ReadUShort();
            int applied = 0;
            for (int i = 0; i < count; i++)
            {
                ProgressValue value = ProgressCodec.Read(reader);
                if (IsOwnedByOtherSync(value.Name))
                    continue;
                if (ApplyOne(globals, value))
                    applied++;
            }
            appliedRemote += applied;
            CoopLog.Debug("Progress: applied " + applied + " global(s) from host");
        }

        private static bool IsOwnedByOtherSync(string name)
        {
            for (int i = 0; i < OwnedByOtherSync.Length; i++)
            {
                if (string.Equals(OwnedByOtherSync[i], name, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static bool ApplyOne(FsmVariables globals, ProgressValue value)
        {
            // A name the host has but we do not means a different mod set; the
            // handshake already warned about that, so skip quietly.
            try
            {
                switch (value.Kind)
                {
                    case ProgressKind.Bool:
                    {
                        FsmBool target = globals.FindFsmBool(value.Name);
                        if (target == null) return false;
                        target.Value = value.BoolValue;
                        return true;
                    }
                    case ProgressKind.Int:
                    {
                        FsmInt target = globals.FindFsmInt(value.Name);
                        if (target == null) return false;
                        target.Value = value.IntValue;
                        return true;
                    }
                    case ProgressKind.Float:
                    {
                        FsmFloat target = globals.FindFsmFloat(value.Name);
                        if (target == null) return false;
                        target.Value = value.FloatValue;
                        return true;
                    }
                    case ProgressKind.String:
                    {
                        FsmString target = globals.FindFsmString(value.Name);
                        if (target == null) return false;
                        target.Value = value.StringValue;
                        return true;
                    }
                    default:
                        return false;
                }
            }
            catch (Exception ex)
            {
                CoopLog.Debug("Progress apply failed for " + value.Name + ": " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------ collection

        /// <summary>
        /// Flattens every scalar global into ProgressValue records.
        /// Enumeration goes through the public variable-list fields; the
        /// elements themselves are the same FsmBool/FsmInt/... objects the
        /// rest of the mod reads and writes.
        /// </summary>
        private static List<ProgressValue> Collect(FsmVariables variables)
        {
            List<ProgressValue> values = new List<ProgressValue>(256);
            if (variables == null)
                return values;

            AddList(values, Field<FsmBool>(variables, "BoolVariables"), ProgressKind.Bool, "BoolVariables");
            AddList(values, Field<FsmInt>(variables, "IntVariables"), ProgressKind.Int, "IntVariables");
            AddList(values, Field<FsmFloat>(variables, "FloatVariables"), ProgressKind.Float, "FloatVariables");
            AddList(values, Field<FsmString>(variables, "StringVariables"), ProgressKind.String, "StringVariables");
            return values;
        }

        private static T[] Field<T>(object owner, string fieldName)
        {
            try
            {
                FieldInfo field = owner.GetType().GetField(fieldName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field == null)
                    return null;
                return field.GetValue(owner) as T[];
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void AddList<TSource>(List<ProgressValue> values, TSource[] source,
            ProgressKind kind, string what)
        {
            if (source == null || source.Length == 0)
                return;

            for (int i = 0; i < source.Length; i++)
            {
                object entry = source[i];
                if (entry == null)
                    continue;
                string name = NameOf(entry);
                if (string.IsNullOrEmpty(name))
                    continue;
                if (IsOwnedByOtherSync(name))
                    continue;

                try
                {
                    // Soft casts: PlayMaker derives FsmBool/FsmInt/... from a
                    // shared NamedVariable base, so a hard cast would throw on
                    // a build where the list holds a sibling type.
                    switch (kind)
                    {
                        case ProgressKind.Bool:
                        {
                            FsmBool v = entry as FsmBool;
                            if (v != null) values.Add(ProgressValue.Bool(name, v.Value));
                            break;
                        }
                        case ProgressKind.Int:
                        {
                            FsmInt v = entry as FsmInt;
                            if (v != null) values.Add(ProgressValue.Int(name, v.Value));
                            break;
                        }
                        case ProgressKind.Float:
                        {
                            FsmFloat v = entry as FsmFloat;
                            if (v != null) values.Add(ProgressValue.Float(name, v.Value));
                            break;
                        }
                        case ProgressKind.String:
                        {
                            FsmString v = entry as FsmString;
                            if (v != null) values.Add(ProgressValue.Text(name, v.Value));
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    CoopLog.Debug("Progress read failed in " + what + " for " + name + ": " + ex.Message);
                }
            }
        }

        private static string NameOf(object variable)
        {
            try
            {
                PropertyInfo property = variable.GetType().GetProperty("Name",
                    BindingFlags.Public | BindingFlags.Instance);
                if (property != null && property.PropertyType == typeof(string))
                    return (string)property.GetValue(variable, null);

                FieldInfo field = variable.GetType().GetField("Name",
                    BindingFlags.Public | BindingFlags.Instance);
                if (field != null && field.FieldType == typeof(string))
                    return (string)field.GetValue(variable);
            }
            catch (Exception)
            {
                // fall through
            }
            return null;
        }
    }
}
