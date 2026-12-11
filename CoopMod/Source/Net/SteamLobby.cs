using System;
using System.Collections.Generic;
using Steamworks;

namespace MscCoop.Net
{
    /// <summary>
    /// Owns the Steam friends-only lobby used for invites and presence.
    /// Callbacks are pumped by SteamAPI.RunCallbacks(), which MSCLoader already
    /// calls each frame; we only register our own callbacks here.
    ///
    /// MSC restarts Steamworks when returning to the main menu, so this object
    /// must be disposed before the scene changes (CoopNet does that).
    /// </summary>
    /// <summary>Lobby contract (Steam for players, fake for tests).</summary>
    internal interface ILobby
    {
        bool IsInLobby { get; }
        ulong LobbyId { get; }
        ulong HostId();
        List<ulong> Members();
        int MemberCount();
        void Leave();
        void SetData(string key, string value);
        string GetData(string key);
        bool ShowInviteOverlay();
        event Action<ulong, bool> MembershipChanged;
    }

    internal sealed class SteamLobby : ILobby, IDisposable
    {
        private CallResult<LobbyCreated_t> lobbyCreated;
        private CallResult<LobbyEnter_t> lobbyEntered;
        private Callback<LobbyChatUpdate_t> chatUpdate;
        private Callback<GameLobbyJoinRequested_t> joinRequested;
        private Callback<LobbyDataUpdate_t> dataUpdate;

        private CSteamID currentLobby;
        private bool creating;

        public bool IsInLobby { get { return currentLobby.m_SteamID != 0UL; } }
        public bool IsCreating { get { return creating; } }
        public ulong LobbyId { get { return currentLobby.m_SteamID; } }

        public bool IsOwner
        {
            get
            {
                if (!IsInLobby)
                    return false;
                return SteamMatchmaking.GetLobbyOwner(currentLobby).m_SteamID == SteamUser.GetSteamID().m_SteamID;
            }
        }

        /// <summary>Fired for the lobby owner once the lobby exists.</summary>
        public event Action<ulong> LobbyReady;
        /// <summary>Fired for joining players with the lobby id they entered.</summary>
        public event Action<ulong> LobbyJoined;
        /// <summary>Fired when Steam delivers an invite/join request.</summary>
        public event Action<ulong> JoinRequested;
        /// <summary>Remote member joined (true) or left (false).</summary>
        public event Action<ulong, bool> MembershipChanged;
        public event Action<string> Failed;

        public SteamLobby()
        {
            lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            lobbyEntered = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
            chatUpdate = Callback<LobbyChatUpdate_t>.Create(OnChatUpdate);
            joinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            dataUpdate = Callback<LobbyDataUpdate_t>.Create(OnDataUpdate);
        }

        /// <summary>Creates a friends-only lobby so overlay invites work.</summary>
        public void Create()
        {
            if (IsInLobby || creating)
                return;
            creating = true;
            SteamAPICall_t call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, Protocol.MaxPlayers);
            lobbyCreated.Set(call, OnLobbyCreated);
        }

        public void Join(ulong lobbyId)
        {
            if (lobbyId == 0UL || IsInLobby)
                return;
            SteamAPICall_t call = SteamMatchmaking.JoinLobby(new CSteamID(lobbyId));
            lobbyEntered.Set(call, OnLobbyEntered);
            CoopLog.Info("Joining lobby " + lobbyId + "...");
        }

        public void Leave()
        {
            if (!IsInLobby)
                return;
            try
            {
                SteamMatchmaking.LeaveLobby(currentLobby);
            }
            catch (Exception ex)
            {
                CoopLog.Exception("LeaveLobby", ex);
            }
            currentLobby = default(CSteamID);
        }

        public ulong HostId()
        {
            if (!IsInLobby)
                return 0UL;
            CSteamID host = SteamMatchmaking.GetLobbyOwner(currentLobby);
            ulong id = host.m_SteamID;
            if (id != 0UL)
                return id;
            // Fall back to the advertised host id (see Create()).
            string advertised = SteamMatchmaking.GetLobbyData(currentLobby, Protocol.LobbyKeyHost);
            ulong parsed;
            if (!string.IsNullOrEmpty(advertised) && ulong.TryParse(advertised, out parsed))
                return parsed;
            return 0UL;
        }

        public void SetScene(string scene)
        {
            SetData(Protocol.LobbyKeyScene, scene);
        }

        public void SetData(string key, string value)
        {
            if (!IsInLobby || !IsOwner)
                return;
            if (!SteamMatchmaking.SetLobbyData(currentLobby, key, value))
                CoopLog.Debug("SetLobbyData failed for " + key);
        }

        public string GetData(string key)
        {
            if (!IsInLobby)
                return null;
            return SteamMatchmaking.GetLobbyData(currentLobby, key);
        }

        public int MemberCount()
        {
            return IsInLobby ? SteamMatchmaking.GetNumLobbyMembers(currentLobby) : 0;
        }

        public List<ulong> Members()
        {
            List<ulong> result = new List<ulong>();
            if (!IsInLobby)
                return result;
            int count = SteamMatchmaking.GetNumLobbyMembers(currentLobby);
            for (int i = 0; i < count; i++)
            {
                CSteamID member = SteamMatchmaking.GetLobbyMemberByIndex(currentLobby, i);
                result.Add(member.m_SteamID);
            }
            return result;
        }

        /// <summary>Opens the Steam overlay invite dialog for the current lobby.</summary>
        public bool ShowInviteOverlay()
        {
            if (!IsInLobby)
                return false;
            SteamFriends.ActivateGameOverlayInviteDialog(currentLobby);
            return true;
        }

        private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            creating = false;
            if (ioFailure || result.m_eResult != EResult.k_EResultOK || result.m_ulSteamIDLobby == 0UL)
            {
                string reason = ioFailure ? "Steam IO error" : result.m_eResult.ToString();
                CoopLog.Error("Lobby creation failed: " + reason);
                Action<string> failed = Failed;
                if (failed != null)
                    failed(reason);
                return;
            }

            currentLobby = new CSteamID(result.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyType(currentLobby, ELobbyType.k_ELobbyTypeFriendsOnly);
            SteamMatchmaking.SetLobbyData(currentLobby, Protocol.LobbyKeyVersion, Protocol.Version.ToString());

            ulong self = SteamUser.GetSteamID().m_SteamID;
            SteamMatchmaking.SetLobbyData(currentLobby, Protocol.LobbyKeyHost, self.ToString());
            SteamMatchmaking.SetLobbyMemberData(currentLobby, "name", SteamFriends.GetPersonaName());
            SteamMatchmaking.SetLobbyMemberData(currentLobby, "address", self.ToString());

            CoopLog.Info("Lobby created: " + currentLobby.m_SteamID);
            Action<ulong> ready = LobbyReady;
            if (ready != null)
                ready(currentLobby.m_SteamID);
        }

        private void OnLobbyEntered(LobbyEnter_t result, bool ioFailure)
        {
            if (ioFailure || result.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                uint response = result.m_EChatRoomEnterResponse;
                CoopLog.Error("Could not enter lobby (response " + response + ")");
                Action<string> failed = Failed;
                if (failed != null)
                    failed("enter failed: " + response);
                return;
            }

            currentLobby = new CSteamID(result.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyMemberData(currentLobby, "name", SteamFriends.GetPersonaName());
            SteamMatchmaking.SetLobbyMemberData(currentLobby, "address", SteamUser.GetSteamID().m_SteamID.ToString());

            CoopLog.Info("Entered lobby " + currentLobby.m_SteamID);
            Action<ulong> joined = LobbyJoined;
            if (joined != null)
                joined(currentLobby.m_SteamID);
        }

        private void OnChatUpdate(LobbyChatUpdate_t update)
        {
            if (update.m_ulSteamIDLobby != currentLobby.m_SteamID)
                return;

            uint state = update.m_rgfChatMemberStateChange;
            bool entered = (state & (uint)EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0;
            bool left = (state & ((uint)EChatMemberStateChange.k_EChatMemberStateChangeLeft
                | (uint)EChatMemberStateChange.k_EChatMemberStateChangeDisconnected
                | (uint)EChatMemberStateChange.k_EChatMemberStateChangeKicked
                | (uint)EChatMemberStateChange.k_EChatMemberStateChangeBanned)) != 0;

            ulong changed = update.m_ulSteamIDUserChanged;
            Action<ulong, bool> handler = MembershipChanged;
            if (handler == null)
                return;
            if (entered)
                handler(changed, true);
            if (left)
                handler(changed, false);
        }

        private void OnJoinRequested(GameLobbyJoinRequested_t request)
        {
            ulong lobbyId = request.m_steamIDLobby.m_SteamID;
            CoopLog.Info("Steam invite accepted, requesting join to " + lobbyId);
            Action<ulong> handler = JoinRequested;
            if (handler != null)
                handler(lobbyId);
        }

        private void OnDataUpdate(LobbyDataUpdate_t update)
        {
            // Nothing to do: metadata is polled on demand.
        }

        public void Dispose()
        {
            Leave();
            if (lobbyCreated != null) { lobbyCreated.Dispose(); lobbyCreated = null; }
            if (lobbyEntered != null) { lobbyEntered.Dispose(); lobbyEntered = null; }
            if (chatUpdate != null) { chatUpdate.Dispose(); chatUpdate = null; }
            if (joinRequested != null) { joinRequested.Dispose(); joinRequested = null; }
            if (dataUpdate != null) { dataUpdate.Dispose(); dataUpdate = null; }
        }
    }
}
