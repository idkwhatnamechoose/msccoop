using System.Collections.Generic;
using MSCLoader;
using Steamworks;
using MscCoop.Game;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop
{
    /// <summary>
    /// Mono-behaviour that survives scene loads and owns every networking
    /// subsystem. MSCLoader re-creates mod instances on each menu load, so the
    /// single live instance is tracked statically.
    /// </summary>
    internal sealed class CoopNet : MonoBehaviour
    {
        public static CoopNet Instance;

        private SteamTransport transport;
        private SteamLobby lobby;
        private Session session;

        private ObjectRegistry registry;
        private ISessionWorld world; // handshake data bridge
        private PlayerSync players;
        private ObjectSync objects;
        private WorldSync worldSync;
        private FsmSync fsmSync;
        private VehicleSync vehicles;
        private ProgressSync progress;
        private SaveSync saves;

        private readonly Queue<string> pendingChat = new Queue<string>();

        public static string SettingsFolder;
        public static string ModVersion = "0.3.1";

        public bool SteamAvailable { get { return transport != null && transport.IsSteamReady; } }
        public bool IsConnected { get { return session != null && session.IsConnected; } }
        public bool IsHost { get { return session != null && session.IsHost; } }
        public int PeerCount { get { return session != null ? session.PeerCount : 0; } }
        public ObjectRegistry Registry { get { return registry; } }
        public Session Session { get { return session; } }

        public static CoopNet Ensure()
        {
            if (Instance != null)
                return Instance;
            GameObject go = new GameObject("MscCoop");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopNet>();
            return Instance;
        }

        private void Awake()
        {
            Instance = this;
            registry = new ObjectRegistry();
            world = new SnapshotWorld(this);
            players = new PlayerSync(this);
            objects = new ObjectSync(this, registry);
            worldSync = new WorldSync(this);
            fsmSync = new FsmSync(this);
            vehicles = new VehicleSync(this);
            progress = new ProgressSync(this);
            saves = new SaveSync(this) { AutoEnabled = true };
        }

        private void Update()
        {
            float now = Time.realtimeSinceStartup;

            if (transport != null)
                transport.Poll();

            if (session != null)
                session.Tick(now);

            // Ids are deterministic (path hash), so every machine can rescan
            // independently and still agree on what object is which.
            if (registry != null && ModLoader.CurrentScene == CurrentScene.Game)
                registry.Tick(now, 5f);

            if (IsConnected)
            {
                players.Tick(now);
                objects.Tick(now);
                worldSync.Tick(now);
                fsmSync.Tick(now);
                vehicles.Tick(now);
                progress.Tick(now);
                saves.Tick(now);
            }
        }

        private void OnGUI()
        {
            if (players != null)
                players.DrawAvatars();

            // Chat/status overlay is drawn by CoopHud (separate so the game's
            // GUI skin cannot break it).
        }

        // ------------------------------------------------------------ lifecycle

        /// <summary>
        /// Called on every main-menu load. MSC restarts Steamworks when the
        /// player leaves a save, so all Steam objects from the previous run
        /// are stale and must be thrown away first.
        /// </summary>
        public void OnMenuEntered()
        {
            Teardown();
            Initialize();
        }

        /// <summary>Disposes every Steam object; safe to call twice.</summary>
        public void Teardown()
        {
            try
            {
                if (session != null)
                {
                    session.Stop(string.Empty, false);
                    session = null;
                }
                if (players != null) players.Clear();
                if (objects != null) { objects.ResetHooks(); objects.ResetRemoteState(); }
                if (worldSync != null) worldSync.Reset();
                if (fsmSync != null) fsmSync.Reset();
                if (vehicles != null) vehicles.Reset();
                if (progress != null) progress.Reset();
                if (saves != null) saves.Reset();
                if (registry != null) registry.Reset();
                if (lobby != null)
                {
                    lobby.Dispose();
                    lobby = null;
                }
                if (transport != null)
                {
                    transport.Shutdown();
                    transport = null;
                }
            }
            catch (System.Exception ex)
            {
                CoopLog.Exception("Teardown", ex);
            }

            // Never leave the player frozen if the overlay was open.
            CoopHud.SetInputSuppressed(false);
        }

        /// <summary>Called from the main menu once; creates Steam objects early.</summary>
        public void Initialize()
        {
            if (Instance == null)
                Instance = this;
            if (transport != null || lobby != null)
                return; // already initialized for this menu session
            if (!ModLoader.CheckSteam())
            {
                CoopLog.Error("Steam is not running. Co-op needs Steam, since invites go through its overlay.");
                return;
            }

            try
            {
                transport = new SteamTransport();
                lobby = new SteamLobby();
                lobby.JoinRequested += OnJoinRequested;
                lobby.LobbyReady += OnLobbyReady;
                lobby.LobbyJoined += OnLobbyJoined;
                lobby.MembershipChanged += OnMembershipChanged;
                lobby.Failed += OnLobbyFailed;

                players.AttachSession(null);
                objects.AttachSession(null);
                worldSync.AttachSession(null);

                CoopLog.Info("Ready. Use the Co-op menu (F8) or the 'coop' console command.");
            }
            catch (System.Exception ex)
            {
                CoopLog.Exception("Steam initialization", ex);
            }
        }

        public void EnterGame()
        {
            if (registry != null)
                registry.Reset();
        }

        // ---------------------------------------------------------------- roles

        public void HostGame()
        {
            if (!SteamAvailable)
            {
                CoopLog.Error("Steam is not available; cannot host.");
                return;
            }
            if (IsConnected)
            {
                CoopLog.Warn("Already in a session. Leave it first.");
                return;
            }
            lobby.Create();
        }

        private void OnLobbyReady(ulong lobbyId)
        {
            StartSession(true);
            CoopLog.Info("Lobby ready. Press F8 (or use the console) to open the Steam invite dialog.");
        }

        private void OnLobbyJoined(ulong lobbyId)
        {
            CoopLog.Info("Joined lobby " + lobbyId + ", connecting...");
            StartSession(false);

            // Only the host accepts joins; a client that joined via the
            // overlay needs to tell the host its state.
            session.StartClient();
        }

        private void StartSession(bool host)
        {
            session = new Session(transport, lobby, world);
            session.LocalName = SteamFriends.GetPersonaName();

            session.SessionStarted += OnSessionStarted;
            session.SessionEnded += OnSessionEnded;
            session.PeerJoined += OnPeerJoined;
            session.PeerLeft += OnPeerLeft;
            session.GameplayPacket += OnGameplayFrom;
            players.AttachSession(session);
            objects.AttachSession(session);
            worldSync.AttachSession(session);
            progress.AttachSession(session);
            saves.AttachSession(session);

            if (host)
                session.StartHost();
        }

        private void OnSessionStarted()
        {
            CoopLog.Info("Session started.");
        }

        private void OnSessionEnded(string reason)
        {
            CoopLog.Info("Session ended: " + reason);
            objects.ResetRemoteState();
            players.Clear();
            worldSync.Reset();
            if (fsmSync != null) fsmSync.Reset();
            if (vehicles != null) vehicles.Reset();
            if (progress != null) progress.Reset();
            if (saves != null) saves.Reset();
        }

        private void OnPeerJoined(RemotePeer peer)
        {
            PushChat(peer.Name + " connected.");
            // Late joiners need to see the world as it is right now.
            if (IsHost && ModLoader.CurrentScene == CurrentScene.Game)
            {
                objects.SendSnapshotTo(peer.SteamId);
                // The plot lives in PlayMaker globals: push the whole table so
                // a late joiner does not start in his own timeline.
                progress.SendSnapshot(peer.SteamId);
            }
            else if (!IsHost)
            {
                // Client: ask the host for its save slot. The host compares
                // fingerprints and only sends when they differ.
                saves.RequestFromHost_OnConnect();
            }
        }

        private void OnPeerLeft(RemotePeer peer)
        {
            objects.ForgetPeer(peer.SteamId);
            players.RemovePeer(peer.SteamId);
            PushChat(peer.Name + " disconnected.");
        }

        private void OnJoinRequested(ulong lobbyId)
        {
            // A friend accepted an overlay invite: join automatically.
            lobby.Join(lobbyId);
        }

        private void OnMembershipChanged(ulong member, bool joined)
        {
            if (joined)
            {
                // On the host, the session tells us when the handshake is done.
                CoopLog.Debug("Lobby member joined: " + member);
            }
        }

        private void OnLobbyFailed(string reason)
        {
            PushChat("Steam error: " + reason);
        }

        public void Invite()
        {
            if (lobby != null && lobby.ShowInviteOverlay())
                return;
            CoopLog.Warn("Not in a lobby yet. Host first, then invite.");
        }

        public void Leave()
        {
            if (session != null)
                session.Stop("You left the session", true);
            if (lobby != null)
                lobby.Leave();
            objects.ResetRemoteState();
            players.Clear();
            worldSync.Reset();
            if (fsmSync != null) fsmSync.Reset();
            if (vehicles != null) vehicles.Reset();
            if (progress != null) progress.Reset();
            if (saves != null) saves.Reset();
        }

        // ------------------------------------------------------------ packets

        private void OnGameplayFrom(ulong origin, NetReader reader)
        {
            if (reader.Remaining < 1)
                return;
            PacketType type = (PacketType)reader.ReadByte();

            if (players.HandlePacket(origin, type, reader))
                return;
            if (objects.HandlePacket(origin, type, reader))
                return;
            if (worldSync.HandlePacket(origin, type, reader))
                return;
            if (fsmSync.HandlePacket(origin, type, reader))
                return;
            if (vehicles.HandlePacket(origin, type, reader))
                return;
            if (progress.HandlePacket(origin, type, reader))
                return;
            if (saves.HandlePacket(origin, type, reader))
                return;
            if (type == PacketType.ChatMessage)
            {
                string from = reader.ReadString();
                string text = reader.ReadString();
                PushChat(from + ": " + text);
            }
        }

        public void SendChat(string text)
        {
            if (!IsConnected)
            {
                PushChat("Not connected.");
                return;
            }
            NetWriter writer = new NetWriter();
            writer.WriteByte((byte)PacketType.ChatMessage);
            writer.WriteString(SteamFriends.GetPersonaName());
            writer.WriteString(text);
            session.SendGameplay(writer.ToArray(), writer.Length, true);
            PushChat("me: " + text);
        }

        private void PushChat(string line)
        {
            pendingChat.Enqueue(line);
            if (pendingChat.Count > 32)
                pendingChat.Dequeue();
            // The HUD pulls lines once per frame; mirror them into its log
            // immediately so nothing is lost if the overlay is closed.
            CoopHud.AddLine(line);
        }

        /// <summary>Drains one status line per call (IMGUI layout safety).</summary>
        public bool TryTakeChat(out string line)
        {
            if (pendingChat.Count == 0)
            {
                line = null;
                return false;
            }
            line = pendingChat.Dequeue();
            return true;
        }

        // ------------------------------------------------------------ data

        /// <summary>
        /// Per-save fingerprint used to reject mismatched saves. Both players
        /// must run the same save (MSC saves are shared by simply copying them,
        /// and Steam Cloud syncs them between friends' PCs only if they share).
        /// </summary>
        public string SaveFingerprint()
        {
            return registry != null ? registry.SaveFingerprint() : "unknown";
        }

        public string RegistrySignature()
        {
            return registry != null ? registry.RegistrySignature() : "unknown";
        }

        /// <summary>Story/progress sync (PlayMaker globals).</summary>
        public ProgressSync Progress { get { return progress; } }

        /// <summary>Save slot transfer.</summary>
        public SaveSync Saves { get { return saves; } }

        public ulong LobbyId
        {
            get { return lobby != null && lobby.IsInLobby ? lobby.LobbyId : 0UL; }
        }

        /// <summary>Console entry: join a lobby by id (same path as an overlay invite).</summary>
        public void JoinLobbyById(ulong lobbyId)
        {
            if (lobby == null)
            {
                CoopLog.Error("Steam lobby is unavailable");
                return;
            }
            lobby.Join(lobbyId);
        }

        /// <summary>Used by the mod Update hook to keep chat input responsive.</summary>
        public bool ChatMode
        {
            get { return true; }
        }
    }

    /// <summary>Handshake data bridge for Session.</summary>
    internal sealed class SnapshotWorld : ISessionWorld
    {
        private readonly CoopNet net;

        public SnapshotWorld(CoopNet net)
        {
            this.net = net;
        }

        public string SaveFingerprint() { return net.SaveFingerprint(); }
        public string RegistrySignature() { return net.RegistrySignature(); }
        public int RegistryCount { get { return net.Registry != null ? net.Registry.Count : 0; } }
        public bool GameLoaded { get { return ModLoader.CurrentScene == CurrentScene.Game; } }
    }
}
