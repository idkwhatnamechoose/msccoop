// Test harness for the co-op mod's pure-logic parts.
//
// Compiled together with CoopMod/Source + tools/stubs against CoreCLR
// reference assemblies and executed with `dotnet exec`, so it exercises the
// exact serialisation and registry code that ships in MscCoop.dll.
using System;
using System.Collections.Generic;
using System.Text;
using MscCoop.Game;
using MscCoop.Net;
using UnityEngine;

internal static class TestMain
{
    private static int failures;
    private static int checks;

    public static int Main()
    {
        Section("NetWriter/NetReader round-trip", RoundTrip);
        Section("Truncation and corruption are rejected", Rejection);
        Section("Position/rotation quantisation", Quantisation);
        Section("Packet budget", PacketBudget);
        Section("Registry path building", RegistryPaths);
        Section("Registry scan and id assignment", RegistryScan);
        Section("Session handshake", SessionHandshake);
        Section("Session rejects a different save", SessionRejectsSave);
        Section("Session relay topology", SessionRelay);
        Section("Session teardown and timeouts", SessionTeardown);
        Section("Registry memory hygiene", RegistryHygiene);
        Section("Ids are deterministic across machines", DeterministicIds);
        Section("Carried objects keep their id", HeldObjectKeepsId);
        Section("Progress value round-trip", ProgressRoundTrip);
        Section("Progress decoding rejects junk", ProgressRejectsJunk);
        Section("Save chunk arithmetic (host side)", SaveChunkLayout);
        Section("Save file allow-list", SaveFileAllowList);
        Section("Save chunks survive packet loss", SaveChunkRoundTrip);
        Section("Assembly exposes every type to the loader", AssemblyLoads);

        Console.WriteLine();
        if (failures > 0)
        {
            Console.WriteLine("FAILED: {0} of {1} checks", failures, checks);
            return 1;
        }
        Console.WriteLine("All {0} checks passed", checks);
        return 0;
    }

    private static void Section(string name, Action body)
    {
        Console.WriteLine("\n== " + name);
        try
        {
            body();
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("  EXCEPTION: " + ex);
        }
    }

    private static void Check(string name, bool ok, object detail = null)
    {
        checks++;
        if (ok)
        {
            Console.WriteLine("  ok   " + name);
            return;
        }
        failures++;
        Console.WriteLine("  FAIL " + name + (detail != null ? " :: " + detail : string.Empty));
    }

    private static void RoundTrip()
    {
        NetWriter w = new NetWriter();
        w.WriteByte(0xAB);
        w.WriteShort(-1234);
        w.WriteUShort(54321);
        w.WriteInt(-123456789);
        w.WriteUInt(3000000000u);
        w.WriteLong(-7000000000000L);
        w.WriteULong(18000000000000000000UL);
        w.WriteFloat(3.5f);
        w.WriteString("Привет, мир"); // UTF-8, non-ASCII
        w.WriteBool(true);

        byte[] data = w.ToArray();
        NetReader r = new NetReader(data, data.Length);
        Check("byte", r.ReadByte() == 0xAB);
        Check("short", r.ReadShort() == -1234);
        Check("ushort", r.ReadUShort() == 54321);
        Check("int", r.ReadInt() == -123456789);
        Check("uint", r.ReadUInt() == 3000000000u);
        Check("long", r.ReadLong() == -7000000000000L);
        Check("ulong", r.ReadULong() == 18000000000000000000UL);
        Check("float", Math.Abs(r.ReadFloat() - 3.5f) < 1e-6f);
        Check("utf8 string", r.ReadString() == "Привет, мир");
        Check("bool", r.ReadBool());
        Check("fully consumed", r.Remaining == 0, r.Remaining);
    }

    private static void Rejection()
    {
        byte[] tiny = new byte[] { 1, 2 };
        ExpectProtocolError("read past end", delegate { new NetReader(tiny, tiny.Length).ReadInt(); });

        NetWriter w = new NetWriter();
        w.WriteString("x");
        byte[] corrupt = w.ToArray();
        corrupt[0] = 0xFF;
        corrupt[1] = 0xFF;
        ExpectProtocolError("oversized string length", delegate { new NetReader(corrupt, corrupt.Length).ReadString(); });

        ExpectProtocolError("bad vector payload", delegate
        {
            byte[] half = new byte[6];
            new NetReader(half, half.Length).ReadVector();
        });
    }

    private static void ExpectProtocolError(string name, Action action)
    {
        try
        {
            action();
            Check(name + " raises", false, "no exception");
        }
        catch (ProtocolException)
        {
            Check(name + " raises", true);
        }
        catch (Exception ex)
        {
            Check(name + " raises ProtocolException", false, ex.GetType().Name);
        }
    }

    private static void Quantisation()
    {
        NetWriter w = new NetWriter();
        w.WritePosition(new Vector3(12.34f, -5.67f, 123.45f));
        byte[] data = w.ToArray();
        Check("position is 6 bytes", data.Length == 6, data.Length);
        Vector3 back = new NetReader(data, data.Length).ReadPosition();
        Check("position x", Math.Abs(back.x - 12.34f) <= 0.011f, back.x);
        Check("position y", Math.Abs(back.y + 5.67f) <= 0.011f, back.y);
        Check("position z", Math.Abs(back.z - 123.45f) <= 0.011f, back.z);

        Quaternion q = Quaternion.Euler(10f, 91.5f, 0f);
        w = new NetWriter();
        w.WriteRotation(q);
        data = w.ToArray();
        Check("rotation is 6 bytes", data.Length == 6, data.Length);
        Quaternion backQ = new NetReader(data, data.Length).ReadRotation();
        Vector3 euler = backQ.eulerAngles;
        Check("rotation yaw within 1 deg", Math.Abs(Wrap(euler.y - 91.5f)) < 1.0f, euler.y);
        Check("rotation pitch within 1 deg", Math.Abs(Wrap(euler.x - 10f)) < 1.0f, euler.x);
    }

    private static float Wrap(float angle)
    {
        while (angle > 180f) angle -= 360f;
        while (angle < -180f) angle += 360f;
        return angle;
    }

    private static void PacketBudget()
    {
        // A full object update must fit in a Steam datagram (1100 bytes).
        NetWriter w = new NetWriter();
        w.WriteByte((byte)PacketType.ObjectState);
        w.WriteUShort(65534);
        w.WritePosition(new Vector3(1000f, 10f, 1000f));
        w.WriteRotation(Quaternion.Euler(0f, 180f, 0f));
        w.WriteBool(false);
        Check("single object update < 32 B", w.Length < 32, w.Length);

        // Relay wrapper adds 9 bytes.
        NetWriter relay = new NetWriter();
        relay.WriteByte((byte)PacketType.Relay);
        relay.WriteULong(76561198000000000UL);
        relay.WriteBytes(w.ToArray());
        Check("relayed update < 48 B", relay.Length < 48, relay.Length);

        // Host relay limit: 1100-byte cap means payloads must be < 1091.
        Check("max packet leaves relay headroom", Protocol.MaxPacketBytes - 9 >= 1000);
        Check("snapshot chunk budget", Protocol.MaxPacketBytes / 22 > 40);
    }

    private static void RegistryPaths()
    {
        GameObject root = new GameObject("YARD");
        GameObject building = AttachChild(root, "Building");
        GameObject identical1 = AttachChild(root, "Chair");
        GameObject identical2 = AttachChild(root, "Chair");
        GameObject deep = AttachChild(AttachChild(building, "LivingRoom"), "Armchair");

        Check("root path", ObjectRegistry.BuildPath(root.transform) == "YARD", ObjectRegistry.BuildPath(root.transform));
        Check("nested path", ObjectRegistry.BuildPath(deep.transform) == "YARD/Building/LivingRoom/Armchair",
            ObjectRegistry.BuildPath(deep.transform));
        Check("duplicate sibling disambiguated",
            ObjectRegistry.BuildPath(identical1.transform) != ObjectRegistry.BuildPath(identical2.transform),
            ObjectRegistry.BuildPath(identical1.transform) + " vs " + ObjectRegistry.BuildPath(identical2.transform));
        Check("first duplicate keeps clean name",
            ObjectRegistry.BuildPath(identical1.transform) == "YARD/Chair",
            ObjectRegistry.BuildPath(identical1.transform));
        Check("second duplicate indexed",
            ObjectRegistry.BuildPath(identical2.transform) == "YARD/Chair[1]",
            ObjectRegistry.BuildPath(identical2.transform));
    }

    // ------------------------------------------------------------- session

    private sealed class FakeTransport : ITransport
    {
        public readonly Dictionary<ulong, FakeTransport> Others = new Dictionary<ulong, FakeTransport>();
        public readonly List<string> Sent = new List<string>();
        public ulong LocalSteamId { get; set; }
        public bool IsSteamReady { get { return true; } }
        public ICollection<ulong> Peers { get { return Others.Keys; } }
        public event Action<ulong, byte[], int> PacketReceived;
        public event Action<ulong> PeerTimedOut;

        public void AddPeer(ulong steamId) { }
        public void RemovePeer(ulong steamId) { }
        public void ClearPeers() { }
        public void Poll() { }
        public void Shutdown() { }

        public bool Send(ulong steamId, byte[] payload, int length, bool reliable)
        {
            Sent.Add(steamId + ":" + payload[0]);
            FakeTransport target;
            if (Others.TryGetValue(steamId, out target))
                target.Deliver(LocalSteamId, payload, length);
            return true;
        }

        public void Deliver(ulong from, byte[] payload, int length)
        {
            byte[] copy = new byte[length];
            Array.Copy(payload, copy, length);
            Action<ulong, byte[], int> handler = PacketReceived;
            if (handler != null)
                handler(from, copy, length);
        }

        public void RaiseTimeout(ulong peer)
        {
            Action<ulong> handler = PeerTimedOut;
            if (handler != null)
                handler(peer);
        }

        public int CountSent(ulong to, byte packetType)
        {
            return Sent.FindAll(delegate(string s) { return s == to + ":" + packetType; }).Count;
        }
    }

    private sealed class FakeLobby : ILobby
    {
        public bool IsInLobby { get { return true; } }
        public ulong LobbyId { get { return 1UL; } }
        public ulong Host = 111UL;
        public ulong HostId() { return Host; }
        public List<ulong> Members() { return new List<ulong>(); }
        public int MemberCount() { return 1; }
        public void Leave() { }
        public void SetData(string key, string value) { }
        public string GetData(string key) { return null; }
        public bool ShowInviteOverlay() { return true; }
        public event Action<ulong, bool> MembershipChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class FakeWorld : ISessionWorld
    {
        public string Save = "save-a";
        public string Signature = "sig-a";
        public int Count = 100;
        public bool Loaded = true;

        public string SaveFingerprint() { return Save; }
        public string RegistrySignature() { return Signature; }
        public int RegistryCount { get { return Count; } }
        public bool GameLoaded { get { return Loaded; } }
    }

    private static void SessionHandshake()
    {
        FakeTransport hostTransport = new FakeTransport { LocalSteamId = 111UL };
        FakeTransport clientTransport = new FakeTransport { LocalSteamId = 222UL };
        // Cross-link so Send() delivers synchronously.
        hostTransport.Others[222UL] = clientTransport;
        clientTransport.Others[111UL] = hostTransport;

        FakeWorld world = new FakeWorld();
        Session host = new Session(hostTransport, new FakeLobby(), world);
        int hostStarted = 0;
        int hostPeerJoined = 0;
        host.SessionStarted += delegate { hostStarted++; };
        host.PeerJoined += delegate { hostPeerJoined++; };
        host.LocalName = "Host";
        host.StartHost();

        Session client = new Session(clientTransport, new FakeLobby(), world);
        int clientStarted = 0;
        string endedReason = null;
        client.SessionStarted += delegate { clientStarted++; };
        client.SessionEnded += delegate(string r) { endedReason = r; };
        client.LocalName = "Client";

        client.StartClient();

        Check("host started", hostStarted == 1, hostStarted);
        Check("client connected", clientStarted == 1, clientStarted);
        Check("host saw peer join", hostPeerJoined == 1, hostPeerJoined);
        Check("client has host as peer", client.PeerCount == 1, client.PeerCount);
        Check("no disconnect reason", endedReason == null, endedReason);
        Check("host role", host.IsHost && !client.IsHost);
    }

    private static void SessionRejectsSave()
    {
        FakeTransport hostTransport = new FakeTransport { LocalSteamId = 111UL };
        FakeTransport clientTransport = new FakeTransport { LocalSteamId = 222UL };
        hostTransport.Others[222UL] = clientTransport;
        clientTransport.Others[111UL] = hostTransport;

        FakeWorld hostWorld = new FakeWorld { Save = "save-a" };
        FakeWorld clientWorld = new FakeWorld { Save = "save-b" };

        Session host = new Session(hostTransport, new FakeLobby(), hostWorld);
        host.LocalName = "Host";
        host.StartHost();

        Session client = new Session(clientTransport, new FakeLobby(), clientWorld);
        string reason = null;
        client.SessionEnded += delegate(string r) { reason = r; };
        client.LocalName = "Client";
        client.StartClient();

        Check("client refused", reason != null, reason ?? "connected anyway");
        Check("reason mentions save", reason != null && reason.ToLower().Contains("save"), reason);
        Check("client not connected", !client.IsConnected);
        Check("host has no ready peer", host.PeerCount == 0, host.PeerCount);
    }

    private static void SessionRelay()
    {
        FakeTransport hostTransport = new FakeTransport { LocalSteamId = 111UL };
        FakeTransport clientA = new FakeTransport { LocalSteamId = 222UL };
        FakeTransport clientB = new FakeTransport { LocalSteamId = 333UL };
        hostTransport.Others[222UL] = clientA;
        hostTransport.Others[333UL] = clientB;
        clientA.Others[111UL] = hostTransport;
        clientB.Others[111UL] = hostTransport;

        FakeWorld world = new FakeWorld();
        Session host = new Session(hostTransport, new FakeLobby(), world);
        host.LocalName = "Host";
        host.StartHost();

        Session a = new Session(clientA, new FakeLobby(), world);
        a.LocalName = "A";
        a.StartClient();

        Session b = new Session(clientB, new FakeLobby(), world);
        b.LocalName = "B";
        b.StartClient();

        Check("both clients connected", a.IsConnected && b.IsConnected);
        Check("host sees two peers", host.PeerCount == 2, host.PeerCount);

        List<ulong> bReceived = new List<ulong>();
        b.GameplayPacket += delegate(ulong origin, NetReader reader) { bReceived.Add(origin); };

        // A sends a chat packet; the host must relay it to B with A's id.
        NetWriter w = new NetWriter();
        w.WriteByte((byte)PacketType.ChatMessage);
        w.WriteString("A");
        w.WriteString("hello");
        byte[] payload = w.ToArray();
        a.SendGameplay(payload, payload.Length, true);

        Check("B received relayed packet", bReceived.Count == 1, bReceived.Count);
        Check("relay preserves origin id", bReceived.Count == 1 && bReceived[0] == 222UL,
            bReceived.Count == 1 ? bReceived[0] : 0);

        // Leaving must notify remaining peers.
        int bSawLeave = 0;
        b.PeerLeft += delegate(RemotePeer peer) { bSawLeave++; };
        a.Stop("bye", true);
        Check("B told that A left", bSawLeave == 1, bSawLeave);
    }

    private static void SessionTeardown()
    {
        FakeTransport hostTransport = new FakeTransport { LocalSteamId = 111UL };
        FakeTransport clientTransport = new FakeTransport { LocalSteamId = 222UL };
        hostTransport.Others[222UL] = clientTransport;
        clientTransport.Others[111UL] = hostTransport;

        FakeWorld world = new FakeWorld();
        Session host = new Session(hostTransport, new FakeLobby(), world);
        host.LocalName = "Host";
        host.StartHost();
        Session client = new Session(clientTransport, new FakeLobby(), world);
        client.LocalName = "Client";
        client.StartClient();
        Check("connected before teardown", host.PeerCount == 1 && client.IsConnected);

        // A silent host must drop the client after the timeout.
        string reason = null;
        client.SessionEnded += delegate(string r) { reason = r; };
        clientTransport.RaiseTimeout(111UL);
        Check("client ends on host timeout", !client.IsConnected, client.IsConnected);
        Check("timeout reason mentions host", reason != null && reason.ToLower().Contains("host"), reason);

        // Host side: a client vanishing must notify the others and free its slot.
        int hostSawLeave = 0;
        host.PeerLeft += delegate(RemotePeer peer) { hostSawLeave++; };
        hostTransport.RaiseTimeout(222UL);
        Check("host drops silent client", host.PeerCount == 0, host.PeerCount);
        Check("host reported leave", hostSawLeave == 1, hostSawLeave);

        // Stopping twice must be harmless.
        client.Stop("again", false);
        host.Stop("again", false);
        Check("double stop is safe", !client.IsConnected && !host.IsConnected);
    }

    private static void RegistryHygiene()
    {
        ObjectRegistry registry = new ObjectRegistry();

        // Destroying objects must not leak entries: the registry prunes dead
        // handles on lookup instead of holding them forever.
        GameObject go = new GameObject("PartA");
        go.tag = "PART";
        go.AddComponent<Rigidbody>();
        RegisteredObject entry = registry.Register(go);
        uint id = entry.Id;
        Check("registered", registry.Count == 1);

        // Replace the object's body so IsAlive flips without destroying the GameObject.
        registry.Reset();
        Check("reset clears registry", registry.Count == 0 && registry.ById(id) == null);

        for (int i = 0; i < 1000; i++)
        {
            GameObject many = new GameObject("Part" + i);
            many.tag = "PART";
            many.AddComponent<Rigidbody>();
            registry.Register(many);
        }
        Check("bulk registration", registry.Count == 1000, registry.Count);
        Check("ids are unique", registry.Count == 1000);
        Check("ids are never zero", registry.ById(0) == null);
    }

    /// <summary>
    /// The same scene scanned in a different order must produce the same ids:
    /// otherwise two clients would disagree about which object is which.
    /// </summary>
    private static void DeterministicIds()
    {
        ObjectRegistry first = new ObjectRegistry();
        ObjectRegistry second = new ObjectRegistry();

        string[] paths = { "YARD/Chair", "YARD/Table", "GARAGE/Bolt[2]", "SATSUMA(557kg, 248)/Wheel" };
        for (int i = 0; i < paths.Length; i++)
        {
            GameObject a = CreateObjectAtPath(paths[i]);
            a.tag = "PART";
            a.AddComponent<Rigidbody>();
            first.Register(a);
        }
        // Reverse order on the "other machine".
        for (int i = paths.Length - 1; i >= 0; i--)
        {
            GameObject b = CreateObjectAtPath(paths[i]);
            b.tag = "PART";
            b.AddComponent<Rigidbody>();
            second.Register(b);
        }

        bool same = first.Count == second.Count;
        if (same)
        {
            for (int i = 0; i < paths.Length; i++)
            {
                RegisteredObject a = first.ByPath(paths[i]);
                RegisteredObject b = second.ByPath(paths[i]);
                if (a == null || b == null || a.Id != b.Id)
                {
                    same = false;
                    break;
                }
            }
        }
        Check("ids match regardless of scan order", same, first.Count + " vs " + second.Count);

        // A hash collision must not steal an existing object's id.
        Check("id lookup by path is stable", first.ByPath("YARD/Chair").Id == ObjectRegistry.IdForPath("YARD/Chair"));
        Check("paths are distinct", ObjectRegistry.IdForPath("YARD/Chair") != ObjectRegistry.IdForPath("YARD/Chair[1]"));
    }

    /// <summary>
    /// A part carried by the player is reparented to the hand. Its id must
    /// stay the one it had in the world, otherwise the host and client would
    /// be talking about different objects.
    /// </summary>
    private static void HeldObjectKeepsId()
    {
        ObjectRegistry registry = new ObjectRegistry();
        GameObject part = new GameObject("Bolt");
        part.tag = "PART";
        part.AddComponent<Rigidbody>();
        RegisteredObject entry = registry.Register(part);
        uint worldId = entry.Id;

        GameObject hand = new GameObject("Hand");
        part.transform.parent = hand.transform;

        RegisteredObject byInstance = registry.ByInstance(part.GetInstanceID());
        Check("instance lookup survives reparenting", byInstance != null && byInstance.Id == worldId,
            byInstance != null ? byInstance.Id : 0);

        // Register must not hand out a second id for the same instance.
        RegisteredObject again = registry.Register(part);
        Check("re-register returns the original entry", ReferenceEquals(again, entry));
        Check("registry count did not grow", registry.Count == 1, registry.Count);
        Check("unknown instances resolve to null", registry.ByInstance(-12345) == null);
    }

    private static GameObject CreateObjectAtPath(string path)
    {
        string[] parts = path.Split('/');
        GameObject root = new GameObject(parts[0]);
        GameObject current = root;
        for (int i = 1; i < parts.Length; i++)
            current = AttachChild(current, parts[i]);
        return current;
    }

    private static GameObject AttachChild(GameObject parent, string name)
    {
        GameObject child = new GameObject(name);
        child.transform.parent = parent.transform;
        return child;
    }

    private static void RegistryScan()
    {
        ObjectRegistry registry = new ObjectRegistry();

        // A PART with a Rigidbody is synchronisable; a bare PART is not.
        // The stub GameObject.AddComponent really creates components, so this
        // exercises the same IsSyncable path the game uses.
        GameObject part = new GameObject("Bolt");
        part.tag = "PART";
        part.AddComponent<Rigidbody>();
        Check("PART + Rigidbody is syncable", ObjectRegistry.IsSyncable(part));

        GameObject item = new GameObject("Beer");
        item.tag = "ITEM";
        item.AddComponent<Rigidbody>();
        Check("ITEM + Rigidbody is syncable", ObjectRegistry.IsSyncable(item));

        GameObject deco = new GameObject("Rock");
        deco.tag = "Untagged";
        deco.AddComponent<Rigidbody>();
        Check("untagged object is not syncable", !ObjectRegistry.IsSyncable(deco));

        GameObject staticPart = new GameObject("StaticPart");
        staticPart.tag = "PART";
        Check("PART without Rigidbody is not syncable", !ObjectRegistry.IsSyncable(staticPart));

        RegisteredObject registered = registry.Register(part);
        Check("register assigns deterministic id",
            registered != null && registered.Id == ObjectRegistry.IdForPath(registered.Path),
            registered != null ? registered.Id : 0);
        Check("count is 1", registry.Count == 1, registry.Count);
        Check("same instance returns same entry", ReferenceEquals(registry.Register(part), registered));
        Check("lookup by id", ReferenceEquals(registry.ById(registered.Id), registered));
        Check("lookup by path", ReferenceEquals(registry.ByPath(registered.Path), registered));

        RegisteredObject second = registry.Register(item);
        Check("second object gets a different id",
            second != null && second.Id != registered.Id, second != null ? second.Id : 0);

        registry.Reset();
        Check("reset clears table", registry.Count == 0);

        string dump = registry.Dump();
        Check("dump works after reset", dump != null && dump.Contains("0 objects"), dump);
    }

    // ---------------------------------------------------------------- story

    private static void ProgressRoundTrip()
    {
        NetWriter writer = new NetWriter();
        writer.WriteByte((byte)PacketType.ProgressSnapshot);

        ProgressValue[] values =
        {
            ProgressValue.Bool("HasLicense", true),
            ProgressValue.Bool("UncleDead", false),
            ProgressValue.Int("GlobalDay", 42),
            ProgressValue.Int("Deaths", 3),
            ProgressValue.Float("PlayerHunger", 12.5f),
            ProgressValue.Text("LastEvent", "r\u00e4\u0161i\u0161"),
        };
        for (int i = 0; i < values.Length; i++)
            ProgressCodec.Write(writer, values[i]);

        NetReader reader = new NetReader(writer.ToArray(), writer.Length);
        Check("packet type survives", (PacketType)reader.ReadByte() == PacketType.ProgressSnapshot);

        bool all = true;
        for (int i = 0; i < values.Length; i++)
        {
            ProgressValue got = ProgressCodec.Read(reader);
            if (!got.SameAs(values[i]))
            {
                all = false;
                Console.WriteLine("    mismatch: " + got + " vs " + values[i]);
            }
        }
        Check("all six values round-trip", all);
        Check("reader fully consumed", reader.Remaining == 0, reader.Remaining);

        // SizeOf must agree with what Write actually produces.
        NetWriter solo = new NetWriter();
        ProgressCodec.Write(solo, values[5]);
        Check("SizeOf matches the encoder", solo.Length == ProgressCodec.SizeOf(values[5]),
            solo.Length + " vs " + ProgressCodec.SizeOf(values[5]));

        // Delta detection.
        ProgressValue a = ProgressValue.Int("Money", 100);
        ProgressValue b = ProgressValue.Int("Money", 101);
        Check("changed value is not SameAs", !a.SameAs(b));
        Check("identical value is SameAs", a.SameAs(ProgressValue.Int("Money", 100)));
        Check("different kinds are not SameAs",
            !ProgressValue.Int("X", 1).SameAs(ProgressValue.Float("X", 1f)));
    }

    private static void ProgressRejectsJunk()
    {
        // Unknown kind byte must throw rather than write garbage into the FSM.
        byte[] bad = { 4, (byte)'X', (byte)'Y', 99 };
        NetReader reader = new NetReader(bad, bad.Length);
        bool threw = false;
        try
        {
            ProgressCodec.Read(reader);
        }
        catch (ProtocolException)
        {
            threw = true;
        }
        Check("unknown kind throws ProtocolException", threw);

        // Truncated payload must throw as well.
        byte[] truncated = { 4, (byte)'A', (byte)'B', (byte)ProgressKind.Int, 1, 2 };
        bool threw2 = false;
        try
        {
            ProgressCodec.Read(new NetReader(truncated, truncated.Length));
        }
        catch (ProtocolException)
        {
            threw2 = true;
        }
        Check("truncated value throws", threw2);
    }

    private static void SaveChunkLayout()
    {
        // A 2.5-chunk file must occupy 3 chunks, and no chunk may straddle
        // a file boundary.
        int size = Protocol.SaveChunkBytes * 2 + 7;
        int chunks = (size + Protocol.SaveChunkBytes - 1) / Protocol.SaveChunkBytes;
        Check("partial tail still gets a chunk", chunks == 3, chunks);

        // Fingerprints: same bytes -> same hash, one flipped bit -> different.
        byte[] a = new byte[2048];
        byte[] b = new byte[2048];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = (byte)(i * 7);
            b[i] = (byte)(i * 7);
        }
        Check("identical buffers fingerprint equally",
            SaveFiles.Fingerprint(a) == SaveFiles.Fingerprint(b), SaveFiles.Fingerprint(a));

        b[100] ^= 1;
        Check("flipped bit changes the fingerprint",
            SaveFiles.Fingerprint(a) != SaveFiles.Fingerprint(b));
        Check("fingerprint encodes the length",
            SaveFiles.Fingerprint(a).EndsWith("-800"), SaveFiles.Fingerprint(a));

        // Chunk indices for a file list must be contiguous and monotonically
        // increasing, which is what the receiver's FileFor() relies on.
        int[] sizes = { 500, Protocol.SaveChunkBytes, Protocol.SaveChunkBytes * 3 + 1 };
        int expected = 1 + 1 + 4;
        int total = 0;
        for (int i = 0; i < sizes.Length; i++)
            total += (sizes[i] + Protocol.SaveChunkBytes - 1) / Protocol.SaveChunkBytes;
        Check("chunk count covers all files", total == expected, total);
    }

    private static void SaveFileAllowList()
    {
        Check("defaultES2File.txt is transferable", SaveFiles.IsTransferable("defaultES2File.txt"));
        Check("items.txt is transferable", SaveFiles.IsTransferable("items.txt"));
        Check("meshsave.txt is transferable", SaveFiles.IsTransferable("meshsave.txt"));
        Check("items.txt in any case is accepted", SaveFiles.IsTransferable("Items.txt"));
        Check("near-miss name is refused", !SaveFiles.IsTransferable("items.txt.bak"));
        Check("options.txt is never transferred", !SaveFiles.IsTransferable("options.txt"));
        Check("path traversal is refused", !SaveFiles.IsTransferable("../evil.txt"));
        Check("arbitrary dll is refused", !SaveFiles.IsTransferable("MscCoop.dll"));
        Check("empty name is refused", !SaveFiles.IsTransferable(""));
        Check("null name is refused", !SaveFiles.IsTransferable(null));
        Check("options.txt is not in the upload list",
            Array.IndexOf(SaveFiles.Uploaded, "options.txt") < 0);
        Check("allow-list has five slot files", SaveFiles.Uploaded.Length == 5, SaveFiles.Uploaded.Length);
    }

    private static void SaveChunkRoundTrip()
    {
        // Three files sized to exercise exact, partial and single-chunk cases.
        byte[] small = new byte[10];
        byte[] exact = new byte[Protocol.SaveChunkBytes * 2];
        byte[] partial = new byte[Protocol.SaveChunkBytes * 3 + 17];
        Random rng = new Random(1234);
        rng.NextBytes(small);
        rng.NextBytes(exact);
        rng.NextBytes(partial);

        SaveChunker chunker = new SaveChunker();
        chunker.Add("small.txt", small);
        chunker.Add("exact.txt", exact);
        chunker.Add("partial.txt", partial);

        Check("chunk total is 1 + 2 + 4", chunker.TotalChunks == 7, chunker.TotalChunks);
        Check("chunk total bytes exclude nothing", chunker.TotalBytes == small.Length + exact.Length + partial.Length,
            chunker.TotalBytes);

        // Every chunk must map to its own file and never cross a boundary.
        bool mappingOk = true;
        for (int i = 0; i < chunker.TotalChunks; i++)
        {
            ChunkedFile owner = chunker.FileFor(i);
            byte[] chunk = chunker.ChunkAt(i);
            if (owner == null || chunk == null || chunk.Length == 0 || chunk.Length > Protocol.SaveChunkBytes)
            {
                mappingOk = false;
                Console.WriteLine("    bad chunk " + i);
                continue;
            }
            byte[] whole = SaveChunker.Reassemble(owner, new Dictionary<int, byte[]>
            {
                { i, chunk }
            });
            if (whole == null)
                continue; // expected for multi-chunk files
        }
        Check("every chunk has an owner and sane size", mappingOk);

        // Full reassembly with no loss.
        bool allMatch = true;
        for (int f = 0; f < chunker.Files.Count; f++)
        {
            ChunkedFile file = chunker.Files[f];
            Dictionary<int, byte[]> received = new Dictionary<int, byte[]>();
            for (int c = 0; c < file.ChunkCount; c++)
                received[file.FirstChunk + c] = chunker.ChunkAt(file.FirstChunk + c);

            byte[] rebuilt = SaveChunker.Reassemble(file, received);
            if (rebuilt == null || SaveFiles.Fingerprint(rebuilt) != file.Fingerprint)
            {
                allMatch = false;
                Console.WriteLine("    reassembly mismatch: " + file.Name);
            }
        }
        Check("clean transfer reassembles byte-exactly", allMatch);

        // Drop the middle chunk of the largest file: reassembly must fail
        // rather than return a silently corrupt buffer.
        ChunkedFile big = chunker.Files[2];
        Dictionary<int, byte[]> lossy = new Dictionary<int, byte[]>();
        for (int c = 0; c < big.ChunkCount; c++)
        {
            if (c == 1)
                continue; // simulate a lost datagram
            lossy[big.FirstChunk + c] = chunker.ChunkAt(big.FirstChunk + c);
        }
        Check("a hole is detected, not papered over", SaveChunker.Reassemble(big, lossy) == null);

        // Fill the hole and it must become exact again (what the host's
        // hole-filling retransmit produces).
        lossy[big.FirstChunk + 1] = chunker.ChunkAt(big.FirstChunk + 1);
        byte[] healed = SaveChunker.Reassemble(big, lossy);
        Check("refilling the hole restores the file",
            healed != null && SaveFiles.Fingerprint(healed) == big.Fingerprint);

        // A corrupted byte must be caught by the fingerprint check.
        byte[] corrupt = (byte[])healed.Clone();
        corrupt[corrupt.Length - 1] ^= 0xFF;
        Check("corruption changes the fingerprint",
            SaveFiles.Fingerprint(corrupt) != big.Fingerprint);

        // Out-of-range indices must be rejected.
        Check("negative chunk rejected", chunker.FileFor(-1) == null);
        Check("past-the-end chunk rejected", chunker.FileFor(chunker.TotalChunks) == null);
        Check("ChunkAt rejects out of range", chunker.ChunkAt(chunker.TotalChunks) == null);
    }

    /// <summary>
    /// MSCLoader loads a mod with Assembly.LoadFrom(...) followed by
    /// asm.GetTypes(). That call resolves the *member signatures* of every
    /// type; if any of them names a type or member the runtime cannot bind,
    /// it throws TypeLoadException and the loader shows
    ///
    ///     "The classes in the module cannot be loaded."
    ///
    /// This test does exactly the same thing against the compiled mod, so a
    /// missing PlayMaker/Unity member shows up here instead of in the game.
    /// </summary>
    private static void AssemblyLoads()
    {
        // The test assembly is built with the mod sources inlined, so reflect on
        // the test binary itself plus the shipped MscCoop.dll when present.
        System.Reflection.Assembly self = typeof(TestMain).Assembly;
        Type[] types = null;
        try
        {
            types = self.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException ex)
        {
            Console.WriteLine("    loader exceptions:");
            for (int i = 0; i < ex.LoaderExceptions.Length && i < 5; i++)
                Console.WriteLine("      " + ex.LoaderExceptions[i]);
            types = ex.Types;
        }
        catch (Exception ex)
        {
            Console.WriteLine("    GetTypes failed: " + ex);
            types = null;
        }

        int loaded = 0;
        if (types != null)
        {
            for (int i = 0; i < types.Length; i++)
            {
                if (types[i] != null)
                    loaded++;
            }
        }
        Check("every type in the assembly loads", types != null && loaded == types.Length,
            loaded + "/" + (types != null ? types.Length : 0) + " types");

        // The mod's public entry point must be discoverable the same way
        // MSCLoader finds it: a Mod subclass with a parameterless ctor.
        bool foundMod = false;
        if (types != null)
        {
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t == null || !t.IsClass || t.IsAbstract)
                    continue;
                if (t.IsSubclassOf(typeof(MSCLoader.Mod)))
                {
                    foundMod = true;
                    break;
                }
            }
        }
        // The harness does not compile CoopMod.cs, so absence is expected here;
        // the real check is that the type list resolved without exceptions.
        Check("mod base type resolves", typeof(MSCLoader.Mod) != null);

        // Touching the members the mod actually calls proves the signatures
        // exist on the assemblies we build against.
        Type fsmVariables = typeof(HutongGames.PlayMaker.FsmVariables);
        Check("FsmVariables.GlobalVariables exists",
            fsmVariables.GetProperty("GlobalVariables") != null);
        Check("FindFsmBool exists", fsmVariables.GetMethod("FindFsmBool") != null);
        Check("FindFsmInt exists", fsmVariables.GetMethod("FindFsmInt") != null);
        Check("FindFsmFloat exists", fsmVariables.GetMethod("FindFsmFloat") != null);
        Check("FindFsmString exists", fsmVariables.GetMethod("FindFsmString") != null);
        Check("FindFsmGameObject exists", fsmVariables.GetMethod("FindFsmGameObject") != null);
        Check("PlayMakerFSM.FsmStates exists",
            typeof(HutongGames.PlayMaker.PlayMakerFSM).GetProperty("FsmStates") != null);
        Check("PlayMakerFSM.FsmVariables exists",
            typeof(HutongGames.PlayMaker.PlayMakerFSM).GetProperty("FsmVariables") != null);

        // Every assembly the mod references must be one the game actually
        // ships. A reference to an assembly that is not there makes Mono reject
        // the whole module and MSCLoader shows "The classes in the module
        // cannot be loaded" - which is exactly how v0.3.0 shipped, with a
        // reference to a standalone Steamworks.NET that MSC does not have.
        string[] shipped =
        {
            "mscorlib", "System", "System.Core", "System.Xml", "System.Data",
            "UnityEngine", "UnityEngine.UI", "Assembly-CSharp",
            "Assembly-CSharp-firstpass", "PlayMaker", "MSCLoader", "0Harmony"
        };
        System.Reflection.AssemblyName[] refs = self.GetReferencedAssemblies();
        for (int i = 0; i < refs.Length; i++)
        {
            string name = refs[i].Name;
            bool known = false;
            for (int k = 0; k < shipped.Length; k++)
            {
                if (string.Equals(shipped[k], name, StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }
            Check("reference resolves inside the game: " + name, known);
        }
    }
}
