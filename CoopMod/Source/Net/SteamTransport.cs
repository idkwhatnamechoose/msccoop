using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace MscCoop.Net
{
    /// <summary>
    /// Unreliable transport over SteamNetworking P2P. The session layer owns
    /// reliability decisions; this class only moves bytes and tracks liveness.
    /// </summary>
    /// <summary>
    /// Transport contract. Only Steam is implemented for players; the
    /// interface exists so the session logic can be tested without Steam.
    /// </summary>
    internal interface ITransport
    {
        ulong LocalSteamId { get; }
        bool IsSteamReady { get; }
        ICollection<ulong> Peers { get; }
        event Action<ulong, byte[], int> PacketReceived;
        event Action<ulong> PeerTimedOut;
        void AddPeer(ulong steamId);
        void RemovePeer(ulong steamId);
        void ClearPeers();
        bool Send(ulong steamId, byte[] payload, int length, bool reliable);
        void Poll();
        void Shutdown();
    }

    internal sealed class SteamTransport : ITransport
    {
        private const int Channel = 0;

        private readonly Dictionary<ulong, Peer> peers = new Dictionary<ulong, Peer>();
        private readonly List<ulong> scratch = new List<ulong>();
        private readonly byte[] receiveBuffer = new byte[Protocol.MaxPacketBytes];
        private readonly ulong localSteamId;

        private bool steamReady;

        public SteamTransport()
        {
            localSteamId = SteamUser.GetSteamID().m_SteamID;
            SteamNetworking.AllowP2PPacketRelay(true);
            steamReady = true;
        }

        public ulong LocalSteamId { get { return localSteamId; } }
        public bool IsSteamReady { get { return steamReady; } }

        /// <summary>Raw datagrams: sender steam id, buffer, valid length.</summary>
        public event Action<ulong, byte[], int> PacketReceived;

        /// <summary>Raised when a peer has been silent past the timeout.</summary>
        public event Action<ulong> PeerTimedOut;

        public ICollection<ulong> Peers { get { return peers.Keys; } }

        public void AddPeer(ulong steamId)
        {
            if (steamId == 0UL || steamId == localSteamId)
                return;

            Peer peer;
            if (!peers.TryGetValue(steamId, out peer))
            {
                peer = new Peer();
                peers.Add(steamId, peer);
            }
            peer.LastSeen = Time.realtimeSinceStartup;
            try
            {
                SteamNetworking.AcceptP2PSessionWithUser(new CSteamID(steamId));
            }
            catch (Exception ex)
            {
                CoopLog.Exception("AcceptP2PSessionWithUser", ex);
            }
        }

        public void RemovePeer(ulong steamId)
        {
            peers.Remove(steamId);
            try
            {
                SteamNetworking.CloseP2PSessionWithUser(new CSteamID(steamId));
            }
            catch (Exception ex)
            {
                CoopLog.Exception("CloseP2PSessionWithUser", ex);
            }
        }

        public void ClearPeers()
        {
            scratch.Clear();
            scratch.AddRange(peers.Keys);
            for (int i = 0; i < scratch.Count; i++)
                RemovePeer(scratch[i]);
            peers.Clear();
        }

        public bool Send(ulong steamId, byte[] payload, int length, bool reliable)
        {
            if (!steamReady || payload == null || length <= 0 || steamId == 0UL)
                return false;
            if (length > Protocol.MaxPacketBytes)
            {
                CoopLog.Error("Refusing to send oversized packet (" + length + " bytes)");
                return false;
            }
            try
            {
                EP2PSend mode = reliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
                return SteamNetworking.SendP2PPacket(new CSteamID(steamId), payload, (uint)length, mode, Channel);
            }
            catch (Exception ex)
            {
                CoopLog.Exception("SendP2PPacket", ex);
                return false;
            }
        }

        /// <summary>Drains the Steam receive queue; call once per frame.</summary>
        public void Poll()
        {
            if (!steamReady)
                return;

            try
            {
                // Dirty packets can pile up after a stall; draining them all
                // here means gameplay code always sees fresh state.
                int guard = 0;
                for (; guard < 256; guard++)
                {
                    uint available;
                    if (!SteamNetworking.IsP2PPacketAvailable(out available, Channel))
                        break;

                    if (available == 0 || available > Protocol.MaxPacketBytes)
                    {
                        if (available > 0)
                        {
                            byte[] trash = new byte[Math.Min((int)available, 4096)];
                            uint got;
                            CSteamID remote;
                            SteamNetworking.ReadP2PPacket(trash, (uint)trash.Length, out got, out remote, Channel);
                        }
                        continue;
                    }

                    uint size;
                    CSteamID sender;
                    if (!SteamNetworking.ReadP2PPacket(receiveBuffer, (uint)receiveBuffer.Length, out size, out sender, Channel))
                        break;
                    if (size == 0)
                        continue;

                    ulong from = sender.m_SteamID;
                    Peer peer;
                    if (!peers.TryGetValue(from, out peer))
                    {
                        peer = new Peer();
                        peers.Add(from, peer);
                        SteamNetworking.AcceptP2PSessionWithUser(sender);
                    }
                    peer.LastSeen = Time.realtimeSinceStartup;

                    byte[] copy = new byte[size];
                    Buffer.BlockCopy(receiveBuffer, 0, copy, 0, (int)size);
                    Action<ulong, byte[], int> handler = PacketReceived;
                    if (handler == null)
                        continue;
                    try
                    {
                        handler(from, copy, copy.Length);
                    }
                    catch (ProtocolException ex)
                    {
                        CoopLog.Warn("Dropped malformed packet from " + from + ": " + ex.Message);
                    }
                    catch (Exception ex)
                    {
                        CoopLog.Exception("Handling packet", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                CoopLog.Exception("Polling P2P packets", ex);
            }

            ReapTimedOutPeers();
        }

        private void ReapTimedOutPeers()
        {
            scratch.Clear();
            float now = Time.realtimeSinceStartup;
            foreach (KeyValuePair<ulong, Peer> pair in peers)
            {
                if (now - pair.Value.LastSeen > Protocol.PeerTimeoutSeconds)
                    scratch.Add(pair.Key);
            }
            for (int i = 0; i < scratch.Count; i++)
            {
                ulong id = scratch[i];
                peers.Remove(id);
                Action<ulong> timedOut = PeerTimedOut;
                if (timedOut != null)
                    timedOut(id);
                try
                {
                    SteamNetworking.CloseP2PSessionWithUser(new CSteamID(id));
                }
                catch (Exception)
                {
                    // best effort
                }
            }
        }

        /// <summary>Called when returning to the main menu: Steam tears P2P down.</summary>
        public void Shutdown()
        {
            try
            {
                ClearPeers();
            }
            catch (Exception ex)
            {
                CoopLog.Exception("Shutting transport down", ex);
            }
            steamReady = false;
        }

        private sealed class Peer
        {
            public float LastSeen;
        }
    }
}
