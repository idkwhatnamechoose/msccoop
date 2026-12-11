using System;
using System.Collections.Generic;
using MSCLoader;
using Steamworks;

namespace MscCoop.Net
{
    internal enum SessionRole
    {
        None,
        Host,
        Client
    }

    /// <summary>A remote participant tracked by the session.</summary>
    internal sealed class RemotePeer
    {
        public ulong SteamId;
        public string Name = "player";
        public bool Ready;
        public bool IsHost;
        public float LastPacketAt;

        public override string ToString()
        {
            return Name + " (" + SteamId + ")";
        }
    }

    /// <summary>Handshake information the host validates against its own state.</summary>
    internal interface ISessionWorld
    {
        string SaveFingerprint();
        string RegistrySignature();
        int RegistryCount { get; }
        bool GameLoaded { get; }
    }

    /// <summary>
    /// Star-topology session: clients connect to the host only and every
    /// gameplay packet is relayed by the host. That keeps Steam peer
    /// management and ordering in a single place and works even when two
    /// clients cannot establish a direct P2P session.
    /// </summary>
    internal sealed class Session
    {
        private readonly ITransport transport;
        private readonly ILobby lobby;
        private readonly ISessionWorld world;

        private readonly Dictionary<ulong, RemotePeer> peers = new Dictionary<ulong, RemotePeer>();
        private readonly List<ulong> peerScratch = new List<ulong>();

        private readonly NetWriter writer = new NetWriter();

        public Session(ITransport transport, ILobby lobby, ISessionWorld world)
        {
            this.transport = transport;
            this.lobby = lobby;
            this.world = world;
        }

        public SessionRole Role { get; private set; }
        public RemotePeer Host { get; private set; }
        public bool IsConnected { get { return Role != SessionRole.None; } }
        public bool IsHost { get { return Role == SessionRole.Host; } }
        public ulong LocalId { get { return transport.LocalSteamId; } }
        public string LocalName { get; set; }
        public int PeerCount
        {
            get
            {
                if (Role == SessionRole.Host)
                    return peers.Count;
                if (Role == SessionRole.Client)
                    return peers.Count + 1; // other clients + host
                return 0;
            }
        }

        public ICollection<RemotePeer> Peers { get { return peers.Values; } }

        /// <summary>Raised once the handshake completed (host immediately, client after ack).</summary>
        public event Action SessionStarted;
        /// <summary>Host side: a client finished its handshake.</summary>
        public event Action<RemotePeer> PeerJoined;
        /// <summary>A peer went away (host: client; client: host).</summary>
        public event Action<RemotePeer> PeerLeft;
        /// <summary>Session is over; argument is a human readable reason (may be empty).</summary>
        public event Action<string> SessionEnded;
        /// <summary>Gameplay packets. Reader is positioned at the type byte.</summary>
        public event Action<ulong, NetReader> GameplayPacket;

        private float lastHeartbeatAt;
        private float connectStartedAt = -1f;
        private float lastConnectAttemptAt;
        private bool awaitingAck;

        // ---------------------------------------------------------------- host

        /// <summary>Activates the host role; the lobby must already exist.</summary>
        public void StartHost()
        {
            Role = SessionRole.Host;
            Host = new RemotePeer
            {
                SteamId = LocalId,
                Name = LocalName ?? SteamFriends.GetPersonaName(),
                IsHost = true,
                Ready = true
            };
            peers.Clear();
            transport.PacketReceived += OnPacket;
            transport.PeerTimedOut += OnPeerTimedOut;
            lobby.MembershipChanged += OnMembershipChanged;

            List<ulong> members = lobby.Members();
            for (int i = 0; i < members.Count; i++)
                transport.AddPeer(members[i]);

            CoopLog.Info("Hosting. Invite friends with the Steam overlay (Shift+Tab).");
            Action handler = SessionStarted;
            if (handler != null)
                handler();
        }

        // -------------------------------------------------------------- client

        public void StartClient()
        {
            ulong hostId = lobby.HostId();
            if (hostId == 0UL)
            {
                CoopLog.Error("Lobby host is unknown, cannot connect");
                return;
            }

            Role = SessionRole.Client;
            Host = new RemotePeer { SteamId = hostId, Name = "host", IsHost = true, Ready = true };
            peers.Clear();
            transport.PacketReceived += OnPacket;
            transport.PeerTimedOut += OnPeerTimedOut;
            transport.AddPeer(hostId);

            awaitingAck = true;
            connectStartedAt = UnityEngine.Time.realtimeSinceStartup;
            SendHello();
            CoopLog.Info("Connecting to host " + hostId + "...");
        }

        private void SendHello()
        {
            writer.Reset();
            writer.WriteByte((byte)PacketType.Hello);
            writer.WriteUShort(Protocol.Version);
            writer.WriteString(LocalName ?? SteamFriends.GetPersonaName());
            writer.WriteString(world.SaveFingerprint());
            writer.WriteString(world.RegistrySignature());
            writer.WriteUShort((ushort)Math.Min(world.RegistryCount, 65535));
            writer.WriteBool(world.GameLoaded);
            transport.Send(Host.SteamId, writer.ToArray(), writer.Length, true);
            lastConnectAttemptAt = UnityEngine.Time.realtimeSinceStartup;
        }

        // --------------------------------------------------------------- common

        public void Stop(string reason, bool notifyPeers)
        {
            if (Role == SessionRole.None)
                return;

            if (notifyPeers)
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.Disconnect);
                writer.WriteString(reason ?? string.Empty);
                byte[] payload = writer.ToArray();
                if (Role == SessionRole.Host)
                {
                    SendToPeers(payload, payload.Length, true);
                }
                else if (Host != null)
                {
                    // Clients only hold a P2P session with the host.
                    transport.Send(Host.SteamId, payload, payload.Length, true);
                }
            }

            transport.PacketReceived -= OnPacket;
            transport.PeerTimedOut -= OnPeerTimedOut;
            lobby.MembershipChanged -= OnMembershipChanged;

            peers.Clear();
            Host = null;
            Role = SessionRole.None;
            awaitingAck = false;
            connectStartedAt = -1f;

            Action<string> handler = SessionEnded;
            if (handler != null)
                handler(reason ?? string.Empty);
        }

        /// <summary>Host: broadcast to every ready client.</summary>
        public void Broadcast(byte[] payload, int length, bool reliable)
        {
            if (Role != SessionRole.Host)
                return;
            SendToPeers(payload, length, reliable);
        }

        private void SendToPeers(byte[] payload, int length, bool reliable)
        {
            peerScratch.Clear();
            foreach (RemotePeer peer in peers.Values)
            {
                if (peer.Ready)
                    peerScratch.Add(peer.SteamId);
            }
            for (int i = 0; i < peerScratch.Count; i++)
                transport.Send(peerScratch[i], payload, length, reliable);
        }

        /// <summary>
        /// Sends a gameplay packet. Host broadcasts, client sends to the host
        /// which relays it to everybody else.
        /// </summary>
        public void SendGameplay(byte[] payload, int length, bool reliable)
        {
            if (Role == SessionRole.Host)
                SendToPeers(payload, length, reliable);
            else if (Role == SessionRole.Client && Host != null)
                transport.Send(Host.SteamId, payload, length, reliable);
        }

        /// <summary>Host: send to a single client (snapshots, targeted state).</summary>
        public void SendDirect(ulong steamId, byte[] payload, int length, bool reliable)
        {
            if (Role == SessionRole.Host)
                transport.Send(steamId, payload, length, reliable);
        }

        // --------------------------------------------------------------- input

        private void OnPacket(ulong from, byte[] data, int length)
        {
            if (length < 1)
                return;

            NetReader reader = new NetReader(data, length);
            byte type = reader.ReadByte();
            float now = UnityEngine.Time.realtimeSinceStartup;

            if (Role == SessionRole.Host)
            {
                if (type == (byte)PacketType.Hello)
                {
                    HandleHello(from, reader);
                    return;
                }
                if (type == (byte)PacketType.Disconnect)
                {
                    string why = TryString(reader, "client disconnected");
                    DropPeer(from, why, true);
                    return;
                }

                RemotePeer peer;
                if (!peers.TryGetValue(from, out peer) || !peer.Ready)
                    return; // gameplay before the handshake was accepted

                if (type == (byte)PacketType.Heartbeat)
                {
                    peer.LastPacketAt = now;
                    return;
                }

                peer.LastPacketAt = now;
                Dispatch(from, data, length);
                Relay(from, data, length);
                return;
            }

            if (Role != SessionRole.Client || Host == null || from != Host.SteamId)
                return;

            if (type == (byte)PacketType.Relay)
            {
                ulong origin = reader.ReadULong();
                int remaining = length - reader.Offset;
                if (remaining < 1)
                    return;
                byte[] inner = reader.ReadBytes(remaining);
                Dispatch(origin, inner, inner.Length);
                return;
            }

            if (type == (byte)PacketType.HelloAck)
            {
                HandleHelloAck(reader);
                return;
            }

            if (type == (byte)PacketType.Reject)
            {
                RejectReason reason = (RejectReason)reader.ReadByte();
                string message = TryString(reader, string.Empty);
                string text = "Host refused the connection (" + Session.ReasonText(reason) + ")" +
                    (message.Length > 0 ? ": " + message : string.Empty);
                Stop(text, false);
                return;
            }

            if (type == (byte)PacketType.Disconnect)
            {
                string why = TryString(reader, "host closed the session");
                Stop(why, false);
                return;
            }

            if (type == (byte)PacketType.PlayerJoined)
            {
                ulong joinedId = reader.ReadULong();
                string joinedName = TryString(reader, "player");
                if (joinedId != LocalId && !peers.ContainsKey(joinedId))
                {
                    RemotePeer joined = new RemotePeer { SteamId = joinedId, Name = joinedName, Ready = true };
                    peers[joinedId] = joined;
                    transport.AddPeer(joinedId);
                    Action<RemotePeer> handler = PeerJoined;
                    if (handler != null)
                        handler(joined);
                }
                return;
            }

            if (type == (byte)PacketType.PlayerLeft)
            {
                ulong leftId = reader.ReadULong();
                RemotePeer left;
                if (peers.TryGetValue(leftId, out left))
                {
                    peers.Remove(leftId);
                    transport.RemovePeer(leftId);
                    Action<RemotePeer> handler = PeerLeft;
                    if (handler != null)
                        handler(left);
                }
                return;
            }

            if (awaitingAck)
                return;

            if (type == (byte)PacketType.Heartbeat)
            {
                Host.LastPacketAt = now;
                return;
            }

            Host.LastPacketAt = now;
            Dispatch(from, data, length);
        }

        private static string TryString(NetReader reader, string fallback)
        {
            try
            {
                return reader.ReadString();
            }
            catch (ProtocolException)
            {
                return fallback;
            }
        }

        private void Dispatch(ulong origin, byte[] data, int length)
        {
            Action<ulong, NetReader> handler = GameplayPacket;
            if (handler == null)
                return;
            handler(origin, new NetReader(data, length));
        }

        /// <summary>Sends a chat/status line to everybody (used by the host).</summary>
        public void BroadcastChat(string text)
        {
            if (Role != SessionRole.Host || string.IsNullOrEmpty(text))
                return;
            writer.Reset();
            writer.WriteByte((byte)PacketType.ChatMessage);
            writer.WriteString(LocalName ?? SteamFriends.GetPersonaName());
            writer.WriteString(text);
            Broadcast(writer.ToArray(), writer.Length, true);
        }

        /// <summary>Host relays a client packet verbatim to the other clients.</summary>
        private void Relay(ulong origin, byte[] data, int length)
        {
            peerScratch.Clear();
            foreach (RemotePeer peer in peers.Values)
            {
                if (peer.Ready && peer.SteamId != origin)
                    peerScratch.Add(peer.SteamId);
            }
            if (peerScratch.Count == 0)
                return;

            writer.Reset();
            writer.WriteByte((byte)PacketType.Relay);
            writer.WriteULong(origin);
            writer.WriteBytes(data);
            byte[] relayed = writer.ToArray();
            int relayedLength = writer.Length;
            for (int i = 0; i < peerScratch.Count; i++)
                transport.Send(peerScratch[i], relayed, relayedLength, false);
        }

        // ----------------------------------------------------------- handshake

        private void HandleHello(ulong from, NetReader reader)
        {
            ushort version = reader.ReadUShort();
            string name = reader.ReadString();
            string save = reader.ReadString();
            string signature = reader.ReadString();
            reader.ReadUShort();
            bool inGame = reader.ReadBool();

            if (version != Protocol.Version)
            {
                SendReject(from, RejectReason.VersionMismatch, "mod protocol " + version + " vs " + Protocol.Version);
                return;
            }
            if (!world.GameLoaded || !inGame)
            {
                SendReject(from, RejectReason.GameNotStarted, "load a save game on both PCs first");
                return;
            }
            if (peers.Count >= Protocol.MaxPlayers - 1)
            {
                SendReject(from, RejectReason.ServerFull, "lobby is full");
                return;
            }
            if (!string.Equals(world.SaveFingerprint(), save, StringComparison.Ordinal))
            {
                SendReject(from, RejectReason.DifferentSave, "load the same save as the host");
                return;
            }
            bool sameMods = string.Equals(world.RegistrySignature(), signature, StringComparison.Ordinal);
            if (!sameMods)
                CoopLog.Warn("Peer '" + name + "' installed different mods. Only objects present on both sides will sync.");

            RemotePeer peer;
            if (!peers.TryGetValue(from, out peer))
            {
                peer = new RemotePeer();
                peer.SteamId = from;
                peers.Add(from, peer);
            }
            peer.Name = string.IsNullOrEmpty(name) ? from.ToString() : name;
            peer.Ready = true;
            peer.LastPacketAt = UnityEngine.Time.realtimeSinceStartup;
            transport.AddPeer(from);

            writer.Reset();
            writer.WriteByte((byte)PacketType.HelloAck);
            writer.WriteByte(0);
            writer.WriteString(LocalName ?? SteamFriends.GetPersonaName());
            writer.WriteUShort((ushort)peers.Count);
            foreach (RemotePeer p in peers.Values)
            {
                writer.WriteULong(p.SteamId);
                writer.WriteString(p.Name);
            }
            writer.WriteBool(true);
            transport.Send(from, writer.ToArray(), writer.Length, true);

            writer.Reset();
            writer.WriteByte((byte)PacketType.PlayerJoined);
            writer.WriteULong(from);
            writer.WriteString(peer.Name);
            Broadcast(writer.ToArray(), writer.Length, true);

            CoopLog.Info("Player joined: " + peer);
            Action<RemotePeer> joined = PeerJoined;
            if (joined != null)
                joined(peer);
        }

        private void SendReject(ulong to, RejectReason reason, string message)
        {
            writer.Reset();
            writer.WriteByte((byte)PacketType.Reject);
            writer.WriteByte((byte)reason);
            writer.WriteString(message ?? string.Empty);
            transport.Send(to, writer.ToArray(), writer.Length, true);
            CoopLog.Warn("Rejected " + to + ": " + ReasonText(reason) + " " + message);
        }

        private void HandleHelloAck(NetReader reader)
        {
            byte result = reader.ReadByte();
            if (result != 0)
            {
                Stop("Host refused the connection", false);
                return;
            }

            string hostName = reader.ReadString();
            ushort count = reader.ReadUShort();
            peers.Clear();
            for (int i = 0; i < count; i++)
            {
                ulong id = reader.ReadULong();
                string name = reader.ReadString();
                if (id == LocalId)
                    continue;
                RemotePeer peer = new RemotePeer { SteamId = id, Name = name, Ready = true };
                if (Host != null && id == Host.SteamId)
                {
                    Host.Name = name;
                    peer.IsHost = true;
                }
                peers[id] = peer;
                transport.AddPeer(id);
            }
            reader.ReadBool();

            awaitingAck = false;
            connectStartedAt = -1f;

            CoopLog.Info("Connected to host " + (Host != null ? Host.Name : "?") + " (" + peers.Count + " other player(s))");
            Action started = SessionStarted;
            if (started != null)
                started();
        }

        // --------------------------------------------------------------- peers

        private void OnMembershipChanged(ulong member, bool joined)
        {
            if (Role != SessionRole.Host || member == LocalId)
                return;

            if (joined)
                transport.AddPeer(member);
            else
                DropPeer(member, "left the lobby", true);
        }

        private void DropPeer(ulong peerId, string reason, bool notifyOthers)
        {
            RemotePeer existing;
            if (!peers.TryGetValue(peerId, out existing))
                return;

            peers.Remove(peerId);
            transport.RemovePeer(peerId);

            if (notifyOthers && Role == SessionRole.Host)
            {
                writer.Reset();
                writer.WriteByte((byte)PacketType.PlayerLeft);
                writer.WriteULong(peerId);
                Broadcast(writer.ToArray(), writer.Length, true);
            }

            CoopLog.Info("Player left: " + existing.Name + " (" + reason + ")");
            Action<RemotePeer> left = PeerLeft;
            if (left != null)
                left(existing);
        }

        private void OnPeerTimedOut(ulong peerId)
        {
            if (Role == SessionRole.Client)
            {
                Stop("Connection to the host was lost (timeout)", false);
                return;
            }
            DropPeer(peerId, "timed out", true);
        }

        /// <summary>Per-frame maintenance: heartbeats, connect retries, timeouts.</summary>
        public void Tick(float now)
        {
            if (Role == SessionRole.None)
                return;

            if (Role == SessionRole.Client && awaitingAck)
            {
                if (connectStartedAt >= 0f && now - connectStartedAt > Protocol.ConnectTimeoutSeconds)
                {
                    Stop("The host did not answer. Check that it is in game and the mod versions match.", false);
                    return;
                }
                if (now - lastConnectAttemptAt > Protocol.ConnectRetrySeconds)
                    SendHello();
            }

            if (Role == SessionRole.Client && Host != null &&
                now - Host.LastPacketAt > Protocol.PeerTimeoutSeconds)
            {
                Stop("Connection to the host was lost (timeout)", false);
                return;
            }

            if (Role == SessionRole.Host)
            {
                peerScratch.Clear();
                foreach (RemotePeer peer in peers.Values)
                {
                    if (now - peer.LastPacketAt > Protocol.PeerTimeoutSeconds)
                        peerScratch.Add(peer.SteamId);
                }
                for (int i = 0; i < peerScratch.Count; i++)
                    DropPeer(peerScratch[i], "timed out", true);
            }

            if (now - lastHeartbeatAt < Protocol.HeartbeatSeconds)
                return;
            lastHeartbeatAt = now;

            writer.Reset();
            writer.WriteByte((byte)PacketType.Heartbeat);
            writer.WriteUInt((uint)(now * 1000f));
            SendGameplay(writer.ToArray(), writer.Length, false);
        }

        private static string ReasonText(RejectReason reason)
        {
            switch (reason)
            {
                case RejectReason.VersionMismatch: return "mod versions differ";
                case RejectReason.ServerFull: return "lobby full";
                case RejectReason.SaveMismatch: return "different save";
                case RejectReason.GameNotStarted: return "game not loaded";
                case RejectReason.DifferentSave: return "load the same save as the host";
                default: return "unknown reason";
            }
        }
    }
}
