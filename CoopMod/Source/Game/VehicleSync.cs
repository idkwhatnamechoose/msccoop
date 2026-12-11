using System;
using System.Collections.Generic;
using MSCLoader;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Synchronises vehicles by streaming the rigidbody transform of every
    /// known car root. A vehicle is "locally driven" when the local player
    /// sits in it (MSC tracks that in the PlayerCurrentVehicle global); only
    /// then is its simulation authoritative locally. Everybody else applies
    /// interpolated transforms and keeps the car kinematic so physics does not
    /// fight the network.
    /// </summary>
    internal sealed class VehicleSync
    {
        private const float SendInterval = 0.05f; // 20 Hz while moving
        private const float IdleInterval = 0.5f;
        private const float SleepThreshold = 0.05f;

        /// <summary>
        /// MSC's drivable cars. Names are matched as a prefix because the game
        /// appends mass/horsepower hints: "SATSUMA(557kg, 248)".
        /// </summary>
        private static readonly string[] KnownVehicles =
        {
            "SATSUMA",
            "HAYOSIKO",
            "JONNEZ ES",
            "RCO_RUSCKO12",
            "KEKMET",
            "FLATBED",
            "FERNDALE",
            "GIFU",
            "BOAT",
            "COMBINE",
        };

        private readonly CoopNet net;
        private readonly NetWriter writer = new NetWriter();

        private readonly Dictionary<string, VehicleTrack> vehicles = new Dictionary<string, VehicleTrack>();
        private float nextScan;
        private float nextSend;

        // Driver ownership: 0 means nobody is driving it. Only the owner streams
        // the car, everybody else holds it still. Without this two players could
        // enter the same car and each would fight for authority.
        private readonly Dictionary<string, ulong> drivers = new Dictionary<string, ulong>();
        private string lastLocalVehicle;
        private float nextClaimCheck;

        public VehicleSync(CoopNet net)
        {
            this.net = net;
        }

        public void Reset()
        {
            foreach (VehicleTrack track in vehicles.Values)
                track.Restore();
            vehicles.Clear();
            drivers.Clear();
            lastLocalVehicle = null;
            nextScan = 0f;
        }

        public void Tick(float now)
        {
            if (net.Session == null || !net.Session.IsConnected)
                return;

            if (now >= nextScan)
            {
                nextScan = now + 5f;
                Scan();
            }

            if (now >= nextClaimCheck)
            {
                nextClaimCheck = now + 0.5f;
                TrackDriverChange();
            }

            InterpolateRemotes();

            if (now < nextSend)
                return;
            nextSend = now + SendInterval;
            SendLocalVehicles();
        }

        private void Scan()
        {
            string current = CurrentVehicleName();

            GameObject[] roots = UnityEngine.Object.FindObjectsOfType<GameObject>();
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject go = roots[i];
                if (go == null || go.transform.parent != null)
                    continue;

                string match = MatchVehicle(go.name);
                if (match == null)
                    continue;

                if (vehicles.ContainsKey(match))
                    continue;

                VehicleTrack track = new VehicleTrack(match, go);
                vehicles[match] = track;
                CoopLog.Debug("Vehicle tracked: " + match);
            }
        }

        private static string MatchVehicle(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < KnownVehicles.Length; i++)
            {
                if (name.StartsWith(KnownVehicles[i], StringComparison.OrdinalIgnoreCase))
                    return KnownVehicles[i];
            }
            return null;
        }

        /// <summary>
        /// Detects entering/leaving a car and announces the ownership change.
        /// The local player always wins locally (we never block the game), but
        /// other clients are told so they stop streaming that car.
        /// </summary>
        private void TrackDriverChange()
        {
            string current = CurrentVehicleName();
            if (string.Equals(current, lastLocalVehicle, StringComparison.Ordinal))
                return;

            if (!string.IsNullOrEmpty(lastLocalVehicle))
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.VehicleHandoff);
                writer.WriteString(lastLocalVehicle);
                writer.WriteBool(false);
                net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
                drivers[lastLocalVehicle] = 0UL;
            }

            lastLocalVehicle = current;

            if (!string.IsNullOrEmpty(current))
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.VehicleHandoff);
                writer.WriteString(current);
                writer.WriteBool(true);
                net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
                drivers[current] = net.Session.LocalId;
            }
        }

        private void SendLocalVehicles()
        {
            string current = CurrentVehicleName();
            foreach (VehicleTrack track in vehicles.Values)
            {
                if (track.GameObject == null)
                    continue;

                bool locallyDriven = !string.IsNullOrEmpty(current) &&
                    track.GameObject.name.StartsWith(current, StringComparison.OrdinalIgnoreCase);
                if (!locallyDriven)
                    continue;

                ulong driver;
                if (drivers.TryGetValue(track.Name, out driver) && driver != 0UL && driver != net.Session.LocalId)
                    continue;

                Rigidbody body = track.Body;
                if (body == null)
                    continue;

                writer.Reset();
                writer.WriteByte((byte)PacketType.VehicleState);
                writer.WriteString(track.Name);
                writer.WritePosition(track.GameObject.transform.position);
                writer.WriteRotation(track.GameObject.transform.rotation);
                writer.WriteFloat(body.velocity.sqrMagnitude);
                net.Session.SendGameplay(writer.ToArray(), writer.Length, false);
            }
        }

        private void InterpolateRemotes()
        {
            if (vehicles.Count == 0)
                return;

            float t = 1f - Mathf.Exp(-10f * Time.deltaTime);
            string current = CurrentVehicleName();
            foreach (VehicleTrack track in vehicles.Values)
            {
                if (!track.HasRemoteTarget)
                    continue;
                if (!string.IsNullOrEmpty(current) &&
                    track.GameObject != null &&
                    track.GameObject.name.StartsWith(current, StringComparison.OrdinalIgnoreCase))
                    continue;

                track.Interpolate(t);
            }
        }

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            if (type == PacketType.VehicleHandoff)
            {
                string car = reader.ReadString();
                bool entering = reader.ReadBool();
                drivers[car] = entering ? origin : 0UL;
                VehicleTrack handoff;
                if (vehicles.TryGetValue(car, out handoff) && entering && origin != net.Session.LocalId)
                    handoff.Restore(); // let the new driver's packets drive it
                return true;
            }

            if (type != PacketType.VehicleState)
                return false;

            string name = reader.ReadString();
            Vector3 position = reader.ReadPosition();
            Quaternion rotation = reader.ReadRotation();
            reader.ReadFloat(); // speed, reserved for sound/fx

            ulong driver;
            if (drivers.TryGetValue(name, out driver) && driver != 0UL && driver != origin)
                return true; // stale stream from the previous driver

            drivers[name] = origin;

            VehicleTrack track;
            if (!vehicles.TryGetValue(name, out track))
                return true;

            track.PushRemote(position, rotation);
            return true;
        }

        /// <summary>Prefix name of the car the local player is in, or null.</summary>
        private static string CurrentVehicleName()
        {
            try
            {
                var globals = HutongGames.PlayMaker.PlayMakerGlobals.Instance;
                if (globals == null)
                    return null;
                var variable = globals.Variables.FindFsmString("PlayerCurrentVehicle");
                if (variable == null || string.IsNullOrEmpty(variable.Value))
                    return null;
                return variable.Value;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class VehicleTrack
        {
            public readonly string Name;
            public readonly GameObject GameObject;
            public readonly Rigidbody Body;

            private Vector3 remotePosition;
            private Quaternion remoteRotation;
            private Vector3 appliedPosition;
            private Quaternion appliedRotation;
            private bool hasApplied;
            private bool wasKinematic;
            private RigidbodyInterpolation wasInterpolation;

            public bool HasRemoteTarget { get; private set; }

            public VehicleTrack(string name, GameObject go)
            {
                Name = name;
                GameObject = go;
                Body = go.GetComponent<Rigidbody>();
                if (Body != null)
                {
                    wasKinematic = Body.isKinematic;
                    wasInterpolation = Body.interpolation;
                }
            }

            public void PushRemote(Vector3 position, Quaternion rotation)
            {
                remotePosition = position;
                remoteRotation = rotation;
                HasRemoteTarget = true;

                if (Body != null && !Body.isKinematic)
                    Body.isKinematic = true;
            }

            public void Interpolate(float t)
            {
                if (GameObject == null)
                    return;

                appliedPosition = hasApplied ? Vector3.Lerp(appliedPosition, remotePosition, t) : remotePosition;
                appliedRotation = hasApplied ? Quaternion.Slerp(appliedRotation, remoteRotation, t) : remoteRotation;
                hasApplied = true;

                GameObject.transform.position = appliedPosition;
                GameObject.transform.rotation = appliedRotation;
            }

            public void Restore()
            {
                HasRemoteTarget = false;
                if (Body == null)
                    return;
                Body.isKinematic = wasKinematic;
                Body.interpolation = wasInterpolation;
            }
        }
    }
}
