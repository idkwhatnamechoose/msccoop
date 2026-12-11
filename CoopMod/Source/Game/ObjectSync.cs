using System;
using System.Collections.Generic;
using MSCLoader;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Synchronises every registered PART/ITEM object's transform, so that
    /// parts thrown, dropped by mods or spawned at runtime appear at the same
    /// place for every player.
    ///
    /// Authority model (symmetric): whoever *moves* an object owns it. The
    /// owner streams position/rotation at 10 Hz; observers interpolate. When
    /// two players grab the same object, the first grab wins (see ObjectGrab).
    /// That keeps latency low for the player doing something instead of
    /// routing everything through the host like a dedicated server would.
    /// </summary>
    internal sealed class ObjectSync
    {
        private const float SendInterval = 0.1f;
        private const float SleepThreshold = 0.02f;   // m per tick considered "at rest"
        private const float Interpolation = 14f;

        private readonly CoopNet net;
        private readonly ObjectRegistry registry;
        private readonly NetWriter writer = new NetWriter();

        /// <summary>Object id -> owner SteamId (0 = nobody / local authority).</summary>
        private readonly Dictionary<ushort, ulong> owners = new Dictionary<ushort, ulong>();
        /// <summary>Objects we currently drive, with last sent transform.</summary>
        private readonly Dictionary<ushort, LocalTrack> local = new Dictionary<ushort, LocalTrack>();
        /// <summary>Remote objects being interpolated.</summary>
        private readonly Dictionary<ushort, RemoteTrack> remote = new Dictionary<ushort, RemoteTrack>();
        private readonly List<ushort> scratch = new List<ushort>();

        private float nextSend;

        public ObjectSync(CoopNet net, ObjectRegistry registry)
        {
            this.net = net;
            this.registry = registry;
        }

        public void AttachSession(Session session)
        {
            // Registration is idempotent; re-register newly discovered objects.
            if (registry != null)
                registry.ObjectDiscovered -= OnDiscovered;
            if (registry != null)
                registry.ObjectDiscovered += OnDiscovered;
        }

        private void OnDiscovered(RegisteredObject entry)
        {
            if (!local.ContainsKey(entry.Id))
                local[entry.Id] = new LocalTrack();
        }

        public void ResetRemoteState()
        {
            foreach (RemoteTrack track in remote.Values)
                track.Restore();
            remote.Clear();
            owners.Clear();
        }

        public void ForgetPeer(ulong steamId)
        {
            scratch.Clear();
            foreach (KeyValuePair<ushort, ulong> pair in owners)
            {
                if (pair.Value == steamId)
                    scratch.Add(pair.Key);
            }
            for (int i = 0; i < scratch.Count; i++)
            {
                owners.Remove(scratch[i]);
                RemoteTrack track;
                if (remote.TryGetValue(scratch[i], out track))
                {
                    // Give control back to the physics simulation.
                    track.Restore();
                    remote.Remove(scratch[i]);
                }
            }
        }

        // ---------------------------------------------------------------- tick

        public void Tick(float now)
        {
            if (net.Session == null || !net.Session.IsConnected)
                return;

            InterpolateRemotes();

            if (now < nextSend)
                return;
            nextSend = now + SendInterval;
            SendMovedObjects();
        }

        private void InterpolateRemotes()
        {
            if (remote.Count == 0)
                return;
            float dt = Time.deltaTime;
            float t = 1f - Mathf.Exp(-Interpolation * dt);
            scratch.Clear();
            float now = Time.realtimeSinceStartup;
            foreach (KeyValuePair<ushort, RemoteTrack> pair in remote)
            {
                RemoteTrack track = pair.Value;
                if (!track.Apply(t))
                    scratch.Add(pair.Key);
                else if (now - track.LastPacketAt > Protocol.PeerTimeoutSeconds)
                    scratch.Add(pair.Key);
            }
            for (int i = 0; i < scratch.Count; i++)
            {
                RemoteTrack track;
                if (remote.TryGetValue(scratch[i], out track))
                {
                    track.Restore();
                    remote.Remove(scratch[i]);
                }
                owners.Remove(scratch[i]);
            }
        }

        private void SendMovedObjects()
        {
            int budget = Protocol.MaxObjectUpdatesPerTick;
            foreach (KeyValuePair<ushort, LocalTrack> pair in local)
            {
                if (budget <= 0)
                    break;

                RegisteredObject entry = registry.ById(pair.Key);
                if (entry == null || !entry.IsAlive)
                    continue;

                Rigidbody body = entry.Body;
                if (body == null)
                    continue;

                // Objects we don't own and that someone else is moving: skip.
                ulong owner;
                if (owners.TryGetValue(entry.Id, out owner) && owner != 0UL && owner != net.Session.LocalId)
                    continue;

                LocalTrack track = pair.Value;
                Vector3 position = entry.Position;
                Quaternion rotation = entry.Rotation;

                if (!track.HasSent)
                {
                    // First sighting: announce absolute state so late joiners
                    // see the object where it is, not at its prefab location.
                    track.HasSent = true;
                    track.LastPosition = position;
                    track.LastRotation = rotation;
                    SendObjectState(entry, position, rotation, true);
                    budget--;
                    continue;
                }

                float moved = (position - track.LastPosition).sqrMagnitude;
                bool sleep = body.IsSleeping();
                if (moved < SleepThreshold * SleepThreshold && sleep)
                    continue;

                if (moved < 0.0004f && Quaternion.Angle(rotation, track.LastRotation) < 1f)
                    continue;

                track.LastPosition = position;
                track.LastRotation = rotation;
                SendObjectState(entry, position, rotation, false);
                budget--;
            }
        }

        private void SendObjectState(RegisteredObject entry, Vector3 position, Quaternion rotation, bool reliable)
        {
            writer.Reset();
            writer.WriteByte((byte)PacketType.ObjectState);
            writer.WriteUShort(entry.Id);
            writer.WritePosition(position);
            writer.WriteRotation(rotation);
            writer.WriteBool(false); // not a grab, just motion
            net.Session.SendGameplay(writer.ToArray(), writer.Length, reliable);
        }

        // ------------------------------------------------------------- packets

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            switch (type)
            {
                case PacketType.ObjectState:
                    return HandleState(origin, reader);
                case PacketType.ObjectGrab:
                    return HandleGrab(origin, reader);
                case PacketType.ObjectDrop:
                    return HandleDrop(origin, reader);
                case PacketType.ObjectThrow:
                    return HandleThrow(origin, reader);
                case PacketType.ObjectSnapshot:
                    return HandleSnapshot(origin, reader);
                default:
                    return false;
            }
        }

        private bool HandleState(ulong origin, NetReader reader)
        {
            ushort id = reader.ReadUShort();
            Vector3 position = reader.ReadPosition();
            Quaternion rotation = reader.ReadRotation();
            reader.ReadBool();

            Applied(id, origin, position, rotation);
            return true;
        }

        private void Applied(ushort id, ulong origin, Vector3 position, Quaternion rotation)
        {
            RegisteredObject entry = registry.ById(id);
            if (entry == null || !entry.IsAlive)
                return;

            owners[id] = origin;

            // Never fight the local physics simulation for an object we are
            // carrying: MSC would snap it back every frame.
            if (IsHeldLocally(entry))
                return;

            RemoteTrack track;
            if (!remote.TryGetValue(id, out track))
            {
                track = new RemoteTrack(entry);
                remote[id] = track;
            }
            track.Push(position, rotation, Time.realtimeSinceStartup);
        }

        /// <summary>
        /// True when the local player is currently carrying this object. MSC
        /// parents carried parts to the hand, so checking the parent chain is
        /// cheaper and more reliable than reading PlayMaker globals.
        /// </summary>
        private bool IsHeldLocally(RegisteredObject entry)
        {
            Transform transform = entry.Transform;
            if (transform == null)
                return false;
            Transform parent = transform.parent;
            int guard = 0;
            while (parent != null && guard++ < 8)
            {
                string name = parent.name;
                if (name == "Hand" || name == "1Hand_Assemble")
                    return true;
                parent = parent.parent;
            }
            return false;
        }

        private bool HandleGrab(ulong origin, NetReader reader)
        {
            ushort id = reader.ReadUShort();
            RegisteredObject entry = registry.ById(id);
            if (entry == null)
                return true;

            ulong current;
            if (owners.TryGetValue(id, out current) && current != 0UL && current != origin)
            {
                // Deny: somebody else is already carrying it.
                writer.Reset();
                writer.WriteByte((byte)PacketType.ObjectDrop);
                writer.WriteUShort(id);
                writer.WriteBool(false); // not a real drop, just a denial
                net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
                return true;
            }

            owners[id] = origin;
            RemoteTrack track;
            if (remote.TryGetValue(id, out track))
            {
                track.Restore();
                remote.Remove(id);
            }
            return true;
        }

        private bool HandleDrop(ulong origin, NetReader reader)
        {
            ushort id = reader.ReadUShort();
            bool realDrop = reader.ReadBool();
            if (!realDrop)
                return true;

            if (!owners.ContainsKey(id))
                owners[id] = origin;
            return true;
        }

        private bool HandleThrow(ulong origin, NetReader reader)
        {
            ushort id = reader.ReadUShort();
            Vector3 position = reader.ReadPosition();
            Quaternion rotation = reader.ReadRotation();
            Applied(id, origin, position, rotation);
            return true;
        }

        /// <summary>Host pushes the full state of every asleep object to a newcomer.</summary>
        private bool HandleSnapshot(ulong origin, NetReader reader)
        {
            ushort count = reader.ReadUShort();
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.ReadUShort();
                Vector3 position = reader.ReadPosition();
                Quaternion rotation = reader.ReadRotation();
                Applied(id, origin, position, rotation);
            }
            return true;
        }

        /// <summary>Host-side: build a snapshot of all resting objects for a new client.</summary>
        public void SendSnapshotTo(ulong steamId)
        {
            if (!net.IsHost || net.Session == null)
                return;

            // Snapshot is split into multiple packets if needed (1100 B cap).
            List<RegisteredObject> all = new List<RegisteredObject>();
            foreach (RegisteredObject entry in registry.All)
            {
                if (entry.IsAlive)
                    all.Add(entry);
            }

            int index = 0;
            while (index < all.Count)
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.ObjectSnapshot);
                int countOffset = writer.Length;
                writer.WriteUShort(0);
                int count = 0;
                while (index < all.Count && writer.Length < Protocol.MaxPacketBytes - 16)
                {
                    RegisteredObject entry = all[index++];
                    writer.WriteUShort(entry.Id);
                    writer.WritePosition(entry.Position);
                    writer.WriteRotation(entry.Rotation);
                    count++;
                }
                if (count == 0)
                    break;
                byte[] payload = writer.ToArray();
                payload[countOffset] = (byte)(count & 0xFF);
                payload[countOffset + 1] = (byte)(count >> 8);
                // Snapshot goes only to the new client, not the whole session.
                net.Session.SendDirect(steamId, payload, payload.Length, true);
            }
        }

        private sealed class LocalTrack
        {
            public bool HasSent;
            public Vector3 LastPosition;
            public Quaternion LastRotation;
        }

        private sealed class RemoteTrack
        {
            private readonly RegisteredObject entry;
            private readonly Rigidbody body;
            private readonly bool wasKinematic;
            private readonly RigidbodyInterpolation wasInterpolation;
            private readonly bool hadPhysics;

            private Vector3 targetPosition;
            private Quaternion targetRotation;
            private Vector3 appliedPosition;
            private Quaternion appliedRotation;
            private bool hasTarget;

            public float LastPacketAt;

            public RemoteTrack(RegisteredObject entry)
            {
                this.entry = entry;
                body = entry.Body;
                if (body != null)
                {
                    wasKinematic = body.isKinematic;
                    wasInterpolation = body.interpolation;
                    hadPhysics = true;
                    body.isKinematic = true;
                    body.interpolation = RigidbodyInterpolation.None;
                }
            }

            public void Push(Vector3 position, Quaternion rotation, float now)
            {
                targetPosition = position;
                targetRotation = rotation;
                LastPacketAt = now;
                hasTarget = true;
            }

            public bool Apply(float t)
            {
                if (!hasTarget || entry == null || !entry.IsAlive)
                    return false;

                appliedPosition = Vector3.Lerp(
                    appliedPosition == Vector3.zero && !hasApplied ? targetPosition : appliedPosition,
                    targetPosition, t);
                appliedRotation = Quaternion.Slerp(
                    hasApplied ? appliedRotation : targetRotation, targetRotation, t);
                hasApplied = true;

                Transform transform = entry.Transform;
                if (transform != null)
                {
                    transform.position = appliedPosition;
                    transform.rotation = appliedRotation;
                }
                return true;
            }

            private bool hasApplied;

            public void Restore()
            {
                if (!hadPhysics || body == null)
                    return;
                body.isKinematic = wasKinematic;
                body.interpolation = wasInterpolation;
            }
        }
    }
}
