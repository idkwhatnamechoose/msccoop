namespace MscCoop.Net
{
    /// <summary>
    /// Wire protocol constants. Version mismatches are rejected at handshake.
    /// </summary>
    internal static class Protocol
    {
        /// <summary>
        /// Bumped whenever the packet layout changes.
        ///
        /// v2 added the story/save features: a progress snapshot on join
        /// (ProgressSnapshot/ProgressRequest) and the save file transfer
        /// (SaveTransferOffer/Chunk/Done + SaveFileRequest). Peers on different
        /// versions are refused instead of silently ignoring the new packets.
        /// </summary>
        public const ushort Version = 2;

        /// <summary>Steam datagrams must stay well below the old MTU.</summary>
        public const int MaxPacketBytes = 1100;

        /// <summary>Max members in a friends-only lobby; MSC is not fun with more.</summary>
        public const int MaxPlayers = 6;

        /// <summary>Players send their own state this many times per second.</summary>
        public const float PlayerSendHz = 10f;

        /// <summary>World object updates are budgeted per tick.</summary>
        public const int MaxObjectUpdatesPerTick = 24;

        /// <summary>Timeout after which a silent peer is considered dropped.</summary>
        public const float PeerTimeoutSeconds = 20f;

        /// <summary>Heartbeat interval so Steam NAT keep-alive stays warm.</summary>
        public const float HeartbeatSeconds = 5f;

        /// <summary>How long we wait for a connect response before giving up.</summary>
        public const float ConnectTimeoutSeconds = 15f;

        /// <summary>
        /// Bytes of a save file carried by one SaveTransferChunk packet. Kept
        /// well under MaxPacketBytes so the header + checksum always fit.
        /// </summary>
        public const int SaveChunkBytes = 1024;

        /// <summary>
        /// Hard cap on a transferred save file. MSC saves are a few hundred KB;
        /// 8 MB stops a malicious or broken peer from filling the client's disk.
        /// </summary>
        public const int MaxSaveFileBytes = 8 * 1024 * 1024;

        /// <summary>
        /// Chunk packets are unreliable and Steam may drop them, so the host
        /// re-sends the window this many times before giving up on a client.
        /// </summary>
        public const int SaveChunkResendRounds = 12;

        /// <summary>Chunks in flight per round; bounds the send burst.</summary>
        public const int SaveChunkWindow = 48;

        /// <summary>
        /// How long the host waits for a window acknowledgement before it
        /// resends the window. Short enough that a lost packet costs ~0.3 s,
        /// long enough that a slow client is not flooded with duplicates.
        /// </summary>
        public const float SaveAckWaitSeconds = 0.3f;

        /// <summary>
        /// Seconds a client may take to confirm the whole file before the host
        /// abandons the transfer and drops it from the pending queue.
        /// </summary>
        public const float SaveTransferTimeoutSeconds = 120f;

        /// <summary>
        /// Interval for the host's periodic PlayMaker globals scan. The scan is
        /// O(variables) over a few thousand entries, so once a second is cheap
        /// and keeps story progress (quests, purchases, unlocks) converging.
        /// </summary>
        public const float ProgressScanSeconds = 1f;

        /// <summary>Values sent per ProgressSnapshot packet.</summary>
        public const int ProgressValuesPerPacket = 24;

        /// <summary>Connect retry interval.</summary>
        public const float ConnectRetrySeconds = 1f;

        /// <summary>Lobby metadata keys used for discovery/validation.</summary>
        public const string LobbyKeyVersion = "msccoop_v";
        public const string LobbyKeyHost = "msccoop_host";
        public const string LobbyKeyScene = "msccoop_scene";
        public const string LobbyKeySaveName = "msccoop_save";
    }

    /// <summary>Top-level packet types. First byte of every datagram.</summary>
    internal enum PacketType : byte
    {
        Hello = 1,
        HelloAck = 2,
        Reject = 3,
        Disconnect = 4,
        Heartbeat = 5,
        PlayerState = 10,
        PlayerLook = 11,
        ChatMessage = 12,
        AvatarFlags = 13,
        VehicleState = 20,
        VehicleHandoff = 21,
        PassengerState = 22,
        ObjectGrab = 30,
        ObjectDrop = 31,
        ObjectThrow = 32,
        ObjectState = 33,
        ObjectSnapshot = 34,
        ObjectResolve = 35,
        DoorState = 40,
        SwitchState = 41,
        GuiFlags = 42,
        FsmVariable = 43,
        WorldClock = 50,
        WeatherState = 51,
        MoneyState = 52,
        RegistryRequest = 60,
        RegistryResponse = 61,
        RegistryMismatch = 62,
        SaveTransferOffer = 70,
        SaveTransferChunk = 71,
        SaveTransferDone = 72,
        /// <summary>Client -> host: "my save is missing/old, send yours".</summary>
        SaveFileRequest = 73,
        /// <summary>Host -> all: PlayMaker globals (story progress) snapshot.</summary>
        ProgressSnapshot = 74,
        /// <summary>Client -> host: "I just loaded; push the current progress".</summary>
        ProgressRequest = 75,
        /// <summary>Host -> client: a save transfer was refused or broke off.</summary>
        SaveTransferCancel = 76,
        Ping = 80,
        Pong = 81,
        PlayerJoined = 92,
        PlayerLeft = 93,
        Relay = 99,
        SceneChanged = 90,
        ModPresence = 91
    }

    /// <summary>Reason codes for a rejected handshake.</summary>
    internal enum RejectReason : byte
    {
        Unknown = 0,
        VersionMismatch = 1,
        ServerFull = 2,
        SaveMismatch = 3,
        GameNotStarted = 4,
        DifferentSave = 5,
        /// <summary>The client's save cannot host the session state (corrupt or absent).</summary>
        SaveUnavailable = 6
    }

    /// <summary>Identifies what an object sync record refers to.</summary>
    internal enum ObjectKind : byte
    {
        /// <summary>Loose part or item (tag PART/ITEM with a Rigidbody).</summary>
        Pickup = 0,
        /// <summary>Not-yet-spawned prefab clone waiting for a state packet.</summary>
        Prefab = 1,
        /// <summary>A car root transform.</summary>
        Vehicle = 2,
        /// <summary>Any other registered transform (doors, switches, bolt props).</summary>
        Transform = 3,
        /// <summary>A spawned-by-mod item that does not exist on the peer yet.</summary>
        Dynamic = 4
    }
}
