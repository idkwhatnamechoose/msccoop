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
        private readonly Dictionary<uint, ulong> owners = new Dictionary<uint, ulong>();
        /// <summary>Objects we currently drive, with last sent transform.</summary>
        private readonly Dictionary<uint, LocalTrack> local = new Dictionary<uint, LocalTrack>();
        /// <summary>Remote objects being interpolated.</summary>
        private readonly Dictionary<uint, RemoteTrack> remote = new Dictionary<uint, RemoteTrack>();
        private readonly List<uint> scratch = new List<uint>();

        private float nextSend;
        private uint heldId;
        private float nextHeldCheck;

        // MSC's PickUp FSM on the player's hand is the only reliable source of
        // "what am I carrying": parts are not always reparented under the hand
        // (tools, for instance, live elsewhere), so the hierarchy alone lies.
        private const string HandPath = "PLAYER/Pivot/AnimPivot/Camera/FPSCamera/1Hand_Assemble/Hand";
        private static readonly string[] PickupStates = { "Set pivot", "Set pivot 2", "Tool picked" };
        private static readonly string[] DropStates = { "Drop part", "Drop part 2", "Drop tool" };

        private HutongGames.PlayMaker.PlayMakerFSM pickUpFsm;
        private HutongGames.PlayMaker.FsmGameObject pickedObject;
        private bool pickupHooked;

        public ObjectSync(CoopNet net, ObjectRegistry registry)
        {
            this.net = net;
            this.registry = registry;
        }

        public void AttachSession(Session session)
        {
            // Registry lives as long as the mod instance; subscribe only once.
            if (registry != null && !subscribedToRegistry)
            {
                registry.ObjectDiscovered += OnDiscovered;
                subscribedToRegistry = true;
            }
        }

        private bool subscribedToRegistry;

        private void OnDiscovered(RegisteredObject entry)
        {
            if (!local.ContainsKey(entry.Id))
                local[entry.Id] = new LocalTrack();
        }

        public void ResetHooks()
        {
            pickupHooked = false;
            pickUpFsm = null;
            pickedObject = null;
            heldId = 0;
            nextHeldCheck = 0f;
        }

        public void ResetRemoteState()
        {
            foreach (RemoteTrack track in remote.Values)
                track.Restore();
            remote.Clear();
            owners.Clear();
            local.Clear();
            heldId = 0;
        }

        public void ForgetPeer(ulong steamId)
        {
            scratch.Clear();
            foreach (KeyValuePair<uint, ulong> pair in owners)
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

            if (now >= nextHeldCheck)
            {
                nextHeldCheck = now + 0.1f;
                PollHeldObject();
            }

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
            foreach (KeyValuePair<uint, RemoteTrack> pair in remote)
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
            foreach (KeyValuePair<uint, LocalTrack> pair in local)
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
            writer.WriteUInt(entry.Id);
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
            uint id = reader.ReadUInt();
            Vector3 position = reader.ReadPosition();
            Quaternion rotation = reader.ReadRotation();
            reader.ReadBool();

            Applied(id, origin, position, rotation);
            return true;
        }

        private void Applied(uint id, ulong origin, Vector3 position, Quaternion rotation)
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
        /// Watches what the local player carries and announces grab/drop
        /// transitions. MSC reparents a picked-up part under the hand, so the
        /// parent chain is the authoritative signal (no PlayMaker hooks that
        /// would need exact state names).
        /// </summary>
        private void PollHeldObject()
        {
            if (!pickupHooked)
                HookPickup();

            uint current = 0;
            GameObject carried = null;

            if (pickedObject != null && pickedObject.Value != null)
                carried = pickedObject.Value;
            else
                carried = FindHeldFallback();

            if (carried != null)
            {
                // Never register a carried object here: being under the hand
                // changes its path, and a path-derived id would differ from
                // the one every other machine assigned while it was in the
                // world. Only objects the initial scan already knows count.
                RegisteredObject entry = registry.ByInstance(carried.GetInstanceID());
                if (entry != null)
                {
                    current = entry.Id;
                }
                else
                {
                    CoopLog.Debug("Picked up unregistered object '" + carried.name + "'; it will not be shared.");
                }
            }

            if (current == heldId)
                return;

            if (heldId != 0)
                SendDrop(heldId);
            if (current != 0)
                SendGrab(current);
            heldId = current;
        }

        /// <summary>
        /// Hooks the PickUp FSM once. State entry is used as an event source,
        /// not as the only signal: PollHeldObject also samples the FSM's
        /// PickedObject variable, so a missed injection cannot desynchronise
        /// ownership.
        /// </summary>
        private void HookPickup()
        {
            pickupHooked = true;
            GameObject hand = GameObject.Find(HandPath);
            if (hand == null)
            {
                CoopLog.Warn("PickUp hand not found yet; retrying on next scan.");
                pickupHooked = false;
                return;
            }

            HutongGames.PlayMaker.PlayMakerFSM[] fsms = hand.GetComponents<HutongGames.PlayMaker.PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && fsms[i].FsmName == "PickUp")
                {
                    pickUpFsm = fsms[i];
                    break;
                }
            }
            if (pickUpFsm == null)
            {
                CoopLog.Warn("PickUp FSM missing; item grab sync falls back to hierarchy sampling.");
                return;
            }

            pickedObject = pickUpFsm.FsmVariables.FindFsmGameObject("PickedObject");
            if (pickedObject == null)
                CoopLog.Warn("PickedObject variable missing from PickUp FSM.");

            for (int i = 0; i < PickupStates.Length; i++)
            {
                try { pickUpFsm.FsmInject(PickupStates[i], delegate { nextHeldCheck = 0f; }, false, 0, false); }
                catch (Exception) { /* state absent on this build */ }
            }
            for (int i = 0; i < DropStates.Length; i++)
            {
                try { pickUpFsm.FsmInject(DropStates[i], delegate { nextHeldCheck = 0f; }, false, 0, false); }
                catch (Exception) { /* state absent on this build */ }
            }
            CoopLog.Debug("PickUp FSM hooked.");
        }

        private static GameObject FindHeldFallback()
        {
            GameObject hand = GameObject.Find(HandPath);
            if (hand == null)
                return null;
            Transform handTransform = hand.transform;
            if (handTransform.childCount == 0)
                return null;
            Transform child = handTransform.GetChild(0);
            return child != null ? child.gameObject : null;
        }

        private void SendGrab(uint id)
        {
            writer.Reset();
            writer.WriteByte((byte)PacketType.ObjectGrab);
            writer.WriteUInt(id);
            net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
            owners[id] = net.Session.LocalId;
        }

        private void SendDrop(uint id)
        {
            RegisteredObject entry = registry.ById(id);
            Vector3 position = entry != null && entry.IsAlive ? entry.Position : Vector3.zero;

            writer.Reset();
            writer.WriteByte((byte)PacketType.ObjectDrop);
            writer.WriteUInt(id);
            writer.WriteBool(true);
            // Drops are rare and reliable, so use full precision rather than
            // the 1 cm quantisation used for streaming updates.
            writer.WriteVector(position);
            writer.WriteRotation(entry != null && entry.IsAlive ? entry.Rotation : Quaternion.identity);
            net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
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
            uint id = reader.ReadUInt();
            RegisteredObject entry = registry.ById(id);
            if (entry == null)
                return true;

            ulong current;
            if (owners.TryGetValue(id, out current) && current != 0UL && current != origin)
            {
                // Deny: somebody else is already carrying it.
                writer.Reset();
                writer.WriteByte((byte)PacketType.ObjectDrop);
                writer.WriteUInt(id);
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
            uint id = reader.ReadUInt();
            bool realDrop = reader.ReadBool();
            if (!realDrop)
                return true;

            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            if (reader.Remaining >= 12)
            {
                position = reader.ReadVector();
                rotation = reader.ReadQuaternion();
            }

            owners.Remove(id);

            // Place the part where the owner let go of it, then hand control
            // back to local physics.
            RegisteredObject entry = registry.ById(id);
            if (entry != null && entry.IsAlive)
            {
                RemoteTrack track;
                if (remote.TryGetValue(id, out track))
                {
                    track.Restore();
                    remote.Remove(id);
                }
                if (position != Vector3.zero)
                {
                    entry.Transform.position = position;
                    entry.Transform.rotation = rotation;
                }
                if (entry.Body != null)
                {
                    entry.Body.velocity = Vector3.zero;
                    entry.Body.angularVelocity = Vector3.zero;
                    entry.Body.WakeUp();
                }
            }
            return true;
        }

        private bool HandleThrow(ulong origin, NetReader reader)
        {
            uint id = reader.ReadUInt();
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
                uint id = reader.ReadUInt();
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
                    writer.WriteUInt(entry.Id);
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
