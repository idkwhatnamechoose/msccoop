// Build-time stub: Steamworks.NET surface used by the co-op mod.
//
// IMPORTANT: this assembly is emitted as `Assembly-CSharp-firstpass`, not as
// `Steamworks.NET`. My Summer Car does not ship a standalone Steamworks.NET.dll
// - the Steamworks types live inside the game's `Assembly-CSharp-firstpass.dll`
// (which is what MSCLoader itself compiles against: its own ModLoader.cs calls
// `Steamworks.SteamApps.GetCurrentBetaName` while its .csproj references only
// UnityEngine / Assembly-CSharp / Assembly-CSharp-firstpass).
//
// Emitting this stub under the name `Steamworks.NET` produced a mod that
// referenced an assembly the game does not have, and Mono then refused to load
// the whole module - MSCLoader showed "The classes in the module cannot be
// loaded". The working Steam co-op mod for MSC (MSCSteamMP) compiles its
// Steamworks calls against Assembly-CSharp-firstpass and deploys a single DLL.
//
// Signatures verified against Assembly-CSharp-firstpass decompile (MSC build).
using System;

namespace Steamworks
{
    public struct CSteamID
    {
        public ulong m_SteamID;
        public CSteamID(ulong id) { m_SteamID = id; }
        public static CSteamID Nil { get { return default(CSteamID); } }
    }

    public struct SteamAPICall_t
    {
        public ulong m_Handle;
        public static SteamAPICall_t Invalid { get { return default(SteamAPICall_t); } }
    }

    public enum EResult { k_EResultOK = 1, k_EResultFail = 2 }
    public enum ELobbyType { k_ELobbyTypePrivate = 0, k_ELobbyTypeFriendsOnly = 1, k_ELobbyTypePublic = 2, k_ELobbyTypeInvisible = 3 }
    public enum EChatRoomEnterResponse { k_EChatRoomEnterResponseSuccess = 1 }
    public enum EP2PSend
    {
        k_EP2PSendUnreliable = 0,
        k_EP2PSendUnreliableNoDelay = 1,
        k_EP2PSendReliable = 2,
        k_EP2PSendReliableWithBuffering = 3
    }

    [Flags]
    public enum EChatMemberStateChange
    {
        k_EChatMemberStateChangeEntered = 1,
        k_EChatMemberStateChangeLeft = 2,
        k_EChatMemberStateChangeDisconnected = 4,
        k_EChatMemberStateChangeKicked = 8,
        k_EChatMemberStateChangeBanned = 16
    }

    public struct LobbyCreated_t { public EResult m_eResult; public ulong m_ulSteamIDLobby; }
    public struct LobbyEnter_t { public ulong m_ulSteamIDLobby; public uint m_rgfChatPermissions; public bool m_bLocked; public uint m_EChatRoomEnterResponse; }
    public struct LobbyChatUpdate_t { public ulong m_ulSteamIDLobby; public ulong m_ulSteamIDUserChanged; public ulong m_ulSteamIDMakingChange; public uint m_rgfChatMemberStateChange; }
    public struct LobbyDataUpdate_t { public ulong m_ulSteamIDLobby; public ulong m_ulSteamIDMember; public byte m_bSuccess; }

    public struct GameLobbyJoinRequested_t
    {
        public CSteamID m_steamIDLobby;
        public CSteamID m_steamIDFriend;
    }

    public sealed class CallResult<T> : IDisposable
    {
        public delegate void APIDispatchDelegate(T param, bool bIOFailure);
        public CallResult(APIDispatchDelegate func = null) { }
        public static CallResult<T> Create(APIDispatchDelegate func = null) { return null; }
        public void Set(SteamAPICall_t hAPICall, APIDispatchDelegate func = null) { }
        public void Dispose() { }
    }

    public sealed class Callback<T> : IDisposable
    {
        public delegate void DispatchDelegate(T param);
        public Callback(DispatchDelegate func, bool bGameServer = false) { }
        public static Callback<T> Create(DispatchDelegate func) { return null; }
        public void Dispose() { }
    }

    public static class SteamAPI
    {
        public static void RunCallbacks() { }
        public static bool Init() { return true; }
        public static void Shutdown() { }
    }

    public static class SteamUser
    {
        public static CSteamID GetSteamID() { return default(CSteamID); }
        public static bool BLoggedOn() { return true; }
    }

    public static class SteamFriends
    {
        public static string GetPersonaName() { return string.Empty; }
        public static void ActivateGameOverlayInviteDialog(CSteamID steamIDLobby) { }
        public static void ActivateGameOverlay(string pchDialog) { }
        public static bool InviteUserToGame(CSteamID steamIDFriend, string pchConnectString) { return false; }
    }

    public static class SteamMatchmaking
    {
        public static SteamAPICall_t CreateLobby(ELobbyType eLobbyType, int cMaxMembers) { return default(SteamAPICall_t); }
        public static SteamAPICall_t JoinLobby(CSteamID steamIDLobby) { return default(SteamAPICall_t); }
        public static void LeaveLobby(CSteamID steamIDLobby) { }
        public static bool InviteUserToLobby(CSteamID steamIDLobby, CSteamID steamIDInvitee) { return false; }
        public static int GetNumLobbyMembers(CSteamID steamIDLobby) { return 0; }
        public static CSteamID GetLobbyMemberByIndex(CSteamID steamIDLobby, int iMember) { return default(CSteamID); }
        public static string GetLobbyData(CSteamID steamIDLobby, string pchKey) { return string.Empty; }
        public static bool SetLobbyData(CSteamID steamIDLobby, string pchKey, string pchValue) { return true; }
        public static bool DeleteLobbyData(CSteamID steamIDLobby, string pchKey) { return true; }
        public static string GetLobbyMemberData(CSteamID steamIDLobby, CSteamID steamIDUser, string pchKey) { return string.Empty; }
        public static void SetLobbyMemberData(CSteamID steamIDLobby, string pchKey, string pchValue) { }
        public static bool SetLobbyType(CSteamID steamIDLobby, ELobbyType eLobbyType) { return true; }
        public static bool SetLobbyJoinable(CSteamID steamIDLobby, bool bLobbyJoinable) { return true; }
        public static CSteamID GetLobbyOwner(CSteamID steamIDLobby) { return default(CSteamID); }
        public static bool SetLobbyOwner(CSteamID steamIDLobby, CSteamID steamIDNewOwner) { return true; }
    }

    public static class SteamNetworking
    {
        public static bool SendP2PPacket(CSteamID steamIDRemote, byte[] pubData, uint cubData, EP2PSend eP2PSendType, int nChannel = 0) { return true; }
        public static bool IsP2PPacketAvailable(out uint pcubMsgSize, int nChannel = 0) { pcubMsgSize = 0; return false; }
        public static bool ReadP2PPacket(byte[] pubDest, uint cubDest, out uint pcubMsgSize, out CSteamID psteamIDRemote, int nChannel = 0) { pcubMsgSize = 0; psteamIDRemote = default(CSteamID); return false; }
        public static bool AcceptP2PSessionWithUser(CSteamID steamIDRemote) { return true; }
        public static bool CloseP2PSessionWithUser(CSteamID steamIDRemote) { return true; }
        public static bool AllowP2PPacketRelay(bool bAllow) { return true; }
        public static bool GetP2PSessionState(CSteamID steamIDRemote, out P2PSessionState_t pConnectionState) { pConnectionState = default(P2PSessionState_t); return true; }
    }

    public struct P2PSessionState_t
    {
        public byte m_bConnectionActive;
        public byte m_bConnecting;
        public byte m_eP2PSessionError;
        public byte m_bUsingRelay;
        public int m_nBytesQueuedForSend;
        public int m_nPacketsQueuedForSend;
        public uint m_nRemoteIP;
        public ushort m_nRemotePort;
    }
}
