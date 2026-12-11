namespace MscCoop.Net
{
    /// <summary>
    /// Wire protocol constants. Version mismatches are rejected at handshake.
    /// </summary>
    internal static class Protocol
    {
        /// <summary>Bumped whenever the packet layout changes.</summary>
        public const ushort Version = 1;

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
        DifferentSave = 5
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
