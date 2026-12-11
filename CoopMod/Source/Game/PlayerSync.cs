using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MSCLoader;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Synchronises player position, look direction and held item across the
    /// session and draws a simple avatar for every remote player.
    ///
    /// The local player keeps full authority: we only read its transform (never
    /// write it), so driving physics and PlayMaker stay untouched.
    /// </summary>
    internal sealed class PlayerSync
    {
        private const float NameTagHeight = 2.05f;

        private readonly CoopNet net;
        private readonly Dictionary<ulong, RemotePlayer> remotes = new Dictionary<ulong, RemotePlayer>();
        private readonly NetWriter writer = new NetWriter();

        private Transform localPlayer;
        private PlayMakerFSM pickUp;
        private HutongGames.PlayMaker.FsmGameObject pickedObject;
        private float nextSend;

        public PlayerSync(CoopNet net)
        {
            this.net = net;
        }

        public void AttachSession(Session session)
        {
            // Nothing to hook: packets arrive through CoopNet dispatch.
        }

        public void Clear()
        {
            foreach (RemotePlayer player in remotes.Values)
                player.Destroy();
            remotes.Clear();
        }

        public void RemovePeer(ulong steamId)
        {
            RemotePlayer player;
            if (remotes.TryGetValue(steamId, out player))
            {
                player.Destroy();
                remotes.Remove(steamId);
            }
        }

        // ---------------------------------------------------------------- tick

        public void Tick(float now)
        {
            if (net.Session == null || !net.Session.IsConnected)
                return;

            EnsureLocalPlayer();
            if (localPlayer == null)
                return;

            if (now >= nextSend)
            {
                nextSend = now + 1f / Protocol.PlayerSendHz;
                SendState();
            }
        }

        private void EnsureLocalPlayer()
        {
            if (localPlayer != null)
                return;
            GameObject player = GameObject.Find("PLAYER");
            if (player != null)
                localPlayer = player.transform;
        }

        private void SendState()
        {
            Transform eyes = FindEyes();
            Transform source = eyes != null ? eyes : localPlayer;

            writer.Reset();
            writer.WriteByte((byte)PacketType.PlayerState);
            writer.WritePosition(localPlayer.position);
            writer.WriteRotation(source.rotation);
            writer.WriteBool(IsInCar());
            writer.WriteBool(IsHoldingSomething());
            net.Session.SendGameplay(writer.ToArray(), writer.Length, false);
        }

        private bool IsInCar()
        {
            // PlayerCurrentVehicle is the global MSC itself uses to remember
            // the car the player is sitting in (empty when on foot).
            try
            {
                var globals = HutongGames.PlayMaker.PlayMakerGlobals.Instance;
                if (globals == null)
                    return false;
                var variable = globals.Variables.FindFsmString("PlayerCurrentVehicle");
                return variable != null && !string.IsNullOrEmpty(variable.Value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool IsHoldingSomething()
        {
            if (pickUp == null)
                HookPickup();
            return pickedObject != null && pickedObject.Value != null;
        }

        /// <summary>
        /// The hand FSM tracks what the player carries. Hooking it gives us
        /// grab/drop events for free and lets other players see carried items.
        /// </summary>
        private void HookPickup()
        {
            GameObject hand = GameObject.Find("PLAYER/Pivot/AnimPivot/Camera/FPSCamera/1Hand_Assemble/Hand");
            if (hand == null)
                return;
            pickUp = FindFsm(hand, "PickUp");
            if (pickUp == null)
                return;
            pickedObject = pickUp.FsmVariables.FindFsmGameObject("PickedObject");
        }

        private static PlayMakerFSM FindFsm(GameObject go, string name)
        {
            PlayMakerFSM[] fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && fsms[i].FsmName == name)
                    return fsms[i];
            }
            return null;
        }

        private Transform FindEyes()
        {
            if (localPlayer == null)
                return null;
            Transform cam = localPlayer.Find("Pivot/AnimPivot/Camera/FPSCamera/FPSCamera");
            return cam;
        }

        // ------------------------------------------------------------- packets

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            if (type != PacketType.PlayerState)
                return false;

            Vector3 position = reader.ReadPosition();
            Quaternion rotation = reader.ReadRotation();
            bool inCar = reader.ReadBool();
            bool holding = reader.ReadBool();

            RemotePlayer player = GetOrCreate(origin);
            if (player == null)
                return true;

            player.Push(position, rotation, Time.realtimeSinceStartup);
            player.InCar = inCar;
            player.Holding = holding;
            return true;
        }

        private RemotePlayer GetOrCreate(ulong steamId)
        {
            RemotePlayer player;
            if (remotes.TryGetValue(steamId, out player))
                return player;

            if (net.Session == null)
                return null;

            string name = "player";
            foreach (RemotePeer peer in net.Session.Peers)
            {
                if (peer.SteamId == steamId)
                {
                    name = peer.Name;
                    break;
                }
            }
            if (net.Session.Host != null && net.Session.Host.SteamId == steamId)
                name = net.Session.Host.Name;

            player = new RemotePlayer(steamId, name);
            remotes[steamId] = player;
            return player;
        }

        // ----------------------------------------------------------------- draw

        /// <summary>Called from OnGUI: smooths avatars and draws name tags.</summary>
        public void DrawAvatars()
        {
            if (remotes.Count == 0)
                return;

            float now = Time.realtimeSinceStartup;
            foreach (RemotePlayer player in remotes.Values)
                player.Update(now);

            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;

            GUIStyle style = CoopHud.NameStyle;
            if (style == null)
                return;

            Camera camera = Camera.main;
            if (camera == null)
                return;

            foreach (RemotePlayer player in remotes.Values)
            {
                if (!player.HasPosition)
                    continue;

                Vector3 world = player.Position + Vector3.up * NameTagHeight;
                Vector3 screen = camera.WorldToScreenPoint(world);
                if (screen.z <= 0f)
                    continue;

                float distance = Vector3.Distance(camera.transform.position, player.Position);
                float alpha = distance > 40f ? 0f : Mathf.Clamp(1f - distance / 40f, 0.15f, 1f);
                CoopHud.DrawNameTag(style, new Vector2(screen.x, Screen.height - screen.y), player.Name, alpha);
            }
        }
    }

    /// <summary>A remote player's smoothed transform and its name.</summary>
    internal sealed class RemotePlayer
    {
        private const float Smoothing = 12f;

        public readonly ulong SteamId;
        public readonly string Name;
        public bool InCar;
        public bool Holding;

        private Vector3 targetPosition;
        private Quaternion targetRotation;
        private Vector3 position;
        private Quaternion rotation;
        private bool hasPosition;
        private float lastPacketAt;

        public RemotePlayer(ulong steamId, string name)
        {
            SteamId = steamId;
            Name = string.IsNullOrEmpty(name) ? "player" : name;
        }

        public bool HasPosition { get { return hasPosition; } }
        public Vector3 Position { get { return position; } }

        public void Push(Vector3 pos, Quaternion rot, float now)
        {
            targetPosition = pos;
            targetRotation = rot;
            lastPacketAt = now;
            if (!hasPosition)
            {
                position = pos;
                rotation = rot;
                hasPosition = true;
            }
        }

        public void Update(float now)
        {
            if (!hasPosition)
                return;

            float dt = Mathf.Max(0.0001f, Time.deltaTime);
            float t = 1f - Mathf.Exp(-Smoothing * dt);
            position = Vector3.Lerp(position, targetPosition, t);
            rotation = Quaternion.Slerp(rotation, targetRotation, t);

            // A peer that stops updating for 20 s is gone; the session removes it.
            if (now - lastPacketAt > Protocol.PeerTimeoutSeconds)
                hasPosition = false;
        }

        public void Destroy()
        {
            hasPosition = false;
        }
    }
}
