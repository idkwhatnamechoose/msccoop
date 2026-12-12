using System;
using System.Collections.Generic;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Transfers the host's save slot to a client over the co-op session.
    ///
    /// Why this exists: MSC writes progress to disk only when the player saves
    /// (the toilet, or dying). A client that joins mid-story cannot be brought
    /// up to date by gameplay packets alone - plot flags, bought-but-not-yet
    /// installed parts and the graveyard are read from defaultES2File.txt at
    /// load time, before any mod code runs.
    ///
    /// Flow:
    ///   1. Client loads any save (its own, an old copy, a new game).
    ///   2. On connect it sends SaveFileRequest with its slot fingerprint.
    ///   3. Host compares; different -> SaveTransferOffer (file list + sizes).
    ///   4. Client accepts, host streams SaveTransferChunk packets.
    ///   5. Client verifies all fingerprints, then writes every file at once,
    ///      keeping the previous slot as *.msccoop-backup, and asks the player
    ///      to reload the save.
    ///
    /// Files are installed only after the whole set verified, so a transfer
    /// that dies halfway never leaves a half-updated save behind.
    ///
    /// Chunks are sent unreliably in windows and the client acknowledges the
    /// next window index. A reliable Steam send of a 300 KB save stalls the
    /// whole session when one packet is lost; with windows only the holes are
    /// retransmitted.
    /// </summary>
    internal sealed class SaveSync
    {
        private readonly CoopNet net;
        private readonly NetWriter writer = new NetWriter();

        private Session session;

        // Host side: at most one transfer per client.
        private readonly List<Outgoing> outgoing = new List<Outgoing>();

        // Client side.
        private Incoming incoming;
        private float nextRequestAt;
        private bool wantsSave;

        private string status = "no transfer";

        public SaveSync(CoopNet net)
        {
            this.net = net;
        }

        /// <summary>Pull the host's save automatically when the slots differ.</summary>
        public bool AutoEnabled { get; set; }

        /// <summary>
        /// Client joined a session: ask for the host's slot right away. Called
        /// from the peer-joined handler so the request does not wait for the
        /// next five-second tick.
        /// </summary>
        public void RequestFromHost_OnConnect()
        {
            if (session == null || !session.IsConnected || session.IsHost)
                return;
            wantsSave = AutoEnabled;
            nextRequestAt = 0f;
            SendRequest();
        }

        public string Status { get { return status; } }

        public bool HasPendingIncoming
        {
            get { return incoming != null && incoming.Complete; }
        }

        public void AttachSession(Session newSession)
        {
            // A new session object means a new lobby: drop every transfer, or
            // the next one would be acknowledged by rules of the old one.
            session = newSession;
            outgoing.Clear();
            incoming = null;
            nextRequestAt = 0f;
            wantsSave = false;
            status = "no transfer";
        }

        public void Reset()
        {
            outgoing.Clear();
            incoming = null;
            nextRequestAt = 0f;
            wantsSave = false;
            status = "no transfer";
        }

        // --------------------------------------------------------------- commands

        /// <summary>Player asked for the host's save (HUD button / console).</summary>
        public void RequestFromHost()
        {
            if (session == null || !session.IsConnected)
            {
                status = "not connected";
                CoopLog.Warn("Cannot pull the save: not connected to a host.");
                return;
            }
            if (session.IsHost)
            {
                status = "you are the host";
                CoopLog.Warn("You are the host; there is nobody to pull the save from.");
                return;
            }
            wantsSave = true;
            nextRequestAt = 0f;
            status = "asking the host for its save";
            SendRequest();
        }

        /// <summary>Host: push the current slot to every connected client.</summary>
        public void PushToClients()
        {
            if (session == null || !session.IsConnected || !session.IsHost)
            {
                CoopLog.Warn("Only the host can push the save.");
                return;
            }

            List<RemotePeer> peers = new List<RemotePeer>();
            foreach (RemotePeer peer in session.Peers)
            {
                if (peer.Ready)
                    peers.Add(peer);
            }
            if (peers.Count == 0)
            {
                status = "no clients";
                CoopLog.Warn("No clients are connected.");
                return;
            }

            string fingerprint = SaveFiles.SlotFingerprint();
            if (fingerprint.Length == 0)
            {
                CoopLog.Error("There is no save to push: " + SaveFiles.Describe());
                return;
            }
            for (int i = 0; i < peers.Count; i++)
                SendOffer(peers[i].SteamId, fingerprint);
            status = "offered the save to " + peers.Count + " client(s)";
        }

        // ------------------------------------------------------------------ tick

        public void Tick(float now)
        {
            if (session == null || !session.IsConnected)
            {
                outgoing.Clear();
                incoming = null;
                return;
            }

            if (session.IsHost)
                TickHost(now);
            else
                TickClient(now);
        }

        private void TickHost(float now)
        {
            for (int i = outgoing.Count - 1; i >= 0; i--)
            {
                Outgoing transfer = outgoing[i];

                if (now - transfer.StartedAt > Protocol.SaveTransferTimeoutSeconds)
                {
                    SendCancel(transfer.SteamId, "transfer timed out");
                    outgoing.RemoveAt(i);
                    continue;
                }

                if (transfer.WaitingAck)
                {
                    if (now - transfer.LastSentAt <= Protocol.SaveAckWaitSeconds)
                        continue;

                    // The window went unacknowledged: resend it. The client
                    // ignores chunks it already has, so duplicates are free.
                    transfer.NextIndex = transfer.WindowStart;
                    transfer.WaitingAck = false;
                    if (++transfer.Rounds > Protocol.SaveChunkResendRounds)
                    {
                        SendCancel(transfer.SteamId, "transfer stalled");
                        outgoing.RemoveAt(i);
                        continue;
                    }
                    // fall through and send the window again
                }

                SendWindow(transfer);
            }
        }

        private void TickClient(float now)
        {
            // A transfer that stopped producing chunks (host crashed, packets
            // lost, session half-open) must not hang the UI forever.
            if (incoming != null && !incoming.Complete &&
                now - incoming.LastActivityAt > Protocol.SaveTransferTimeoutSeconds)
            {
                CoopLog.Warn("Save transfer stalled; giving up. Ask the host again.");
                status = "transfer stalled";
                incoming = null;
            }

            if (!AutoEnabled && !wantsSave)
                return;
            if (now < nextRequestAt)
                return;

            nextRequestAt = now + 5f;
            SendRequest();
        }

        // ---------------------------------------------------------------- client

        private void SendRequest()
        {
            if (session == null || !session.IsConnected || session.IsHost)
                return;

            writer.Reset();
            writer.WriteByte((byte)PacketType.SaveFileRequest);
            writer.WriteString(SaveFiles.SlotFingerprint());
            writer.WriteBool(wantsSave);
            session.SendGameplay(writer.ToArray(), writer.Length, true);
        }

        private void HandleOffer(ulong origin, NetReader reader)
        {
            if (session == null || session.IsHost)
                return;

            string hostFingerprint = reader.ReadString();
            ushort fileCount = reader.ReadUShort();

            List<IncomingFile> files = new List<IncomingFile>();
            int totalBytes = 0;
            for (int i = 0; i < fileCount; i++)
            {
                string name = reader.ReadString();
                int size = reader.ReadInt();
                string fingerprint = reader.ReadString();

                if (!SaveFiles.IsTransferable(name))
                {
                    CoopLog.Warn("Refusing save file the host offered: " + name);
                    continue;
                }
                if (size <= 0 || size > Protocol.MaxSaveFileBytes)
                {
                    CoopLog.Warn("Refusing save file " + name + ": implausible size " + size);
                    continue;
                }
                IncomingFile file = new IncomingFile(name, size, fingerprint);
                files.Add(file);
                totalBytes += size;
            }

            if (files.Count == 0)
            {
                status = "host offered no usable files";
                return;
            }
            if (totalBytes > Protocol.MaxSaveFileBytes * SaveFiles.Uploaded.Length)
            {
                status = "slot too large; refused";
                CoopLog.Warn("Refusing a save transfer of " + totalBytes + " bytes.");
                return;
            }

            if (string.Equals(SaveFiles.SlotFingerprint(), hostFingerprint, StringComparison.Ordinal))
            {
                status = "save already matches the host";
                CoopLog.Info("Save already matches the host; no transfer needed.");
                return;
            }

            if (incoming == null || incoming.Complete)
                incoming = new Incoming(hostFingerprint);
            incoming.Files.Clear();
            incoming.Files.AddRange(files);
            incoming.TotalBytes = totalBytes;
            incoming.BytesReceived = 0;
            incoming.Complete = false;
            incoming.StartedAt = Time.realtimeSinceStartup;
            incoming.LastActivityAt = incoming.StartedAt;

            status = "receiving " + files.Count + " file(s), " + totalBytes + " bytes";
            SendAck(incoming.NextChunk);

            CoopLog.Info("Host is sending its save: " + files.Count + " file(s), " + totalBytes +
                " bytes. The previous save is kept as *" + SaveFiles.BackupSuffix + ".");
        }

        /// <summary>Client -> host: "send from this chunk index onwards".</summary>
        private void SendAck(int nextChunk)
        {
            if (session == null || !session.IsConnected)
                return;
            writer.Reset();
            writer.WriteByte((byte)PacketType.SaveTransferDone);
            writer.WriteBool(false);            // false = window ack
            writer.WriteUShort((ushort)Math.Min(nextChunk, 65535));
            writer.WriteUShort(0);
            writer.WriteUShort(0);
            session.SendGameplay(writer.ToArray(), writer.Length, true);
        }

        private void HandleChunk(ulong origin, NetReader reader)
        {
            if (session == null || session.IsHost || incoming == null || incoming.Complete)
                return;

            ushort index = reader.ReadUShort();
            ushort length = reader.ReadUShort();
            if (length == 0 || length > Protocol.SaveChunkBytes)
                return;
            byte[] payload = reader.ReadBytes(length);

            int local;
            IncomingFile target = incoming.FileFor(index, out local);
            if (target == null)
                return;

            int offset = local * Protocol.SaveChunkBytes;
            int available = Math.Min(length, target.Size - offset);
            if (available <= 0)
                return;

            incoming.LastActivityAt = Time.realtimeSinceStartup;
            if (!target.Has[local])
            {
                Buffer.BlockCopy(payload, 0, target.Buffer, offset, available);
                target.Has[local] = true;
                target.Received++;
                incoming.BytesReceived += available;
            }

            // Byte accounting alone can lie (a duplicate of the last chunk
            // would push the counter over); completion means every chunk slot
            // of every file is actually filled.
            if (incoming.Complete)
                return;
            if (incoming.NextChunk >= incoming.ChunkTotal)
            {
                CompleteIncoming();
                return;
            }

            // Advance the window once the contiguous prefix is filled.
            int contiguous = incoming.ContiguousChunks();
            if (contiguous > incoming.AckedChunks)
            {
                incoming.AckedChunks = contiguous;
                SendAck(contiguous);
            }
        }

        private void CompleteIncoming()
        {
            // Verify every file before touching the disk: a corrupted chunk
            // must never overwrite a working save.
            for (int i = 0; i < incoming.Files.Count; i++)
            {
                IncomingFile file = incoming.Files[i];
                string actual = SaveFiles.Fingerprint(file.Buffer);
                if (!string.Equals(actual, file.Fingerprint, StringComparison.Ordinal))
                {
                    status = "checksum mismatch on " + file.Name;
                    CoopLog.Error("Save transfer corrupted (" + file.Name + "): local save left untouched. Ask again.");
                    incoming = null;
                    return;
                }
            }

            List<string> written = new List<string>();
            bool failed = false;
            for (int i = 0; i < incoming.Files.Count; i++)
            {
                IncomingFile file = incoming.Files[i];
                string error;
                if (!SaveFiles.TryWrite(file.Name, file.Buffer, out error))
                {
                    failed = true;
                    CoopLog.Error("Could not write " + file.Name + ": " + error);
                    continue;
                }
                written.Add(file.Name);
            }

            incoming.Complete = true;
            status = failed
                ? "save received with errors (" + written.Count + "/" + incoming.Files.Count + ")"
                : "save received - restart the game to load it";

            CoopLog.Info("Received the host's save: " + written.Count + " file(s). Previous save kept as *" +
                SaveFiles.BackupSuffix + ". Quit to the menu and load the save again to pick it up.");

            writer.Reset();
            writer.WriteByte((byte)PacketType.SaveTransferDone);
            writer.WriteBool(true);   // true = finished
            writer.WriteUShort(0);
            writer.WriteUShort(0);
            writer.WriteUShort(0);
            session.SendGameplay(writer.ToArray(), writer.Length, true);
        }

        private void HandleCancel(ulong origin, NetReader reader)
        {
            string reason = reader.ReadString();
            if (incoming != null)
            {
                incoming = null;
                status = "cancelled: " + reason;
                CoopLog.Warn("The host cancelled the save transfer: " + reason);
            }
        }

        // ------------------------------------------------------------------ host

        private void HandleRequest(ulong origin, NetReader reader)
        {
            if (session == null || !session.IsHost)
                return;

            string clientFingerprint = reader.ReadString();
            bool explicitRequest = reader.ReadBool();

            string hostFingerprint = SaveFiles.SlotFingerprint();
            if (hostFingerprint.Length == 0)
            {
                if (explicitRequest)
                {
                    status = "no save to send";
                    SendCancel(origin, "the host has no save on disk yet");
                }
                return;
            }

            if (!explicitRequest && string.Equals(clientFingerprint, hostFingerprint, StringComparison.Ordinal))
                return;

            // Do not restart a transfer that is already in flight for this peer.
            for (int i = 0; i < outgoing.Count; i++)
            {
                if (outgoing[i].SteamId == origin)
                    return;
            }
            SendOffer(origin, hostFingerprint);
        }

        private void SendOffer(ulong steamId, string hostFingerprint)
        {
            Outgoing transfer = new Outgoing(steamId);
            for (int i = 0; i < SaveFiles.Uploaded.Length; i++)
            {
                string name = SaveFiles.Uploaded[i];
                byte[] content;
                string error;
                if (!SaveFiles.TryRead(name, out content, out error))
                {
                    if (error != null)
                        CoopLog.Warn("Skipping " + error);
                    continue;
                }
                transfer.Chunker.Add(name, content);
            }

            if (transfer.Files.Count == 0)
            {
                SendCancel(steamId, "the host has no readable save files");
                return;
            }

            writer.Reset();
            writer.WriteByte((byte)PacketType.SaveTransferOffer);
            writer.WriteString(hostFingerprint);
            writer.WriteUShort((ushort)transfer.Files.Count);
            for (int i = 0; i < transfer.Files.Count; i++)
            {
                writer.WriteString(transfer.Files[i].Name);
                writer.WriteInt(transfer.Files[i].Content.Length);
                writer.WriteString(transfer.Files[i].Fingerprint);
            }
            session.SendDirect(steamId, writer.ToArray(), writer.Length, true);

            // The offer is the client's cue; start streaming on the next tick
            // instead of waiting for an ack the client cannot send yet.
            transfer.WaitingAck = false;
            outgoing.Add(transfer);
            status = "offering the save to " + steamId;
            CoopLog.Info("Offered the save (" + transfer.Files.Count + " file(s), " + transfer.TotalChunks +
                " chunk(s)) to " + steamId + ".");
        }

        private void SendWindow(Outgoing transfer)
        {
            transfer.WindowStart = transfer.NextIndex;
            int sent = 0;
            while (sent < Protocol.SaveChunkWindow && transfer.NextIndex < transfer.TotalChunks)
            {
                int index = transfer.NextIndex++;
                byte[] chunk = transfer.Chunker.ChunkAt(index);

                writer.Reset();
                writer.WriteByte((byte)PacketType.SaveTransferChunk);
                writer.WriteUShort((ushort)index);
                writer.WriteUShort((ushort)chunk.Length);
                writer.WriteBytes(chunk);
                session.SendDirect(transfer.SteamId, writer.ToArray(), writer.Length, false);
                sent++;
            }
            transfer.WaitingAck = true;
            transfer.LastSentAt = Time.realtimeSinceStartup;
        }

        private void SendCancel(ulong steamId, string reason)
        {
            if (session == null || !session.IsConnected)
                return;
            writer.Reset();
            writer.WriteByte((byte)PacketType.SaveTransferCancel);
            writer.WriteString(reason);
            session.SendDirect(steamId, writer.ToArray(), writer.Length, true);
        }

        /// <summary>Host: a client acknowledged a window or finished.</summary>
        private void HandleAck(ulong origin, NetReader reader)
        {
            bool finished = reader.ReadBool();
            ushort nextChunk = reader.ReadUShort();
            reader.ReadUShort();
            reader.ReadUShort();

            if (finished)
            {
                for (int i = outgoing.Count - 1; i >= 0; i--)
                {
                    if (outgoing[i].SteamId == origin)
                        outgoing.RemoveAt(i);
                }
                status = "save delivered";
                CoopLog.Info("Client " + origin + " confirmed the save transfer.");
                return;
            }

            for (int i = 0; i < outgoing.Count; i++)
            {
                Outgoing transfer = outgoing[i];
                if (transfer.SteamId != origin)
                    continue;

                // nextChunk is the client's first contiguous hole. Rewinding
                // there (even backwards) is what refills dropped chunks; the
                // client discards duplicates by index.
                transfer.NextIndex = nextChunk;
                transfer.WaitingAck = false;
                transfer.Rounds = 0;
                return;
            }
        }

        // --------------------------------------------------------------- routing

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            switch (type)
            {
                case PacketType.SaveFileRequest:
                    HandleRequest(origin, reader);
                    return true;
                case PacketType.SaveTransferOffer:
                    HandleOffer(origin, reader);
                    return true;
                case PacketType.SaveTransferChunk:
                    HandleChunk(origin, reader);
                    return true;
                case PacketType.SaveTransferDone:
                    HandleAck(origin, reader);
                    return true;
                case PacketType.SaveTransferCancel:
                    HandleCancel(origin, reader);
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------ data

        /// <summary>A file being received; chunks are tracked per file.</summary>
        private sealed class IncomingFile
        {
            public readonly string Name;
            public readonly int Size;
            public readonly string Fingerprint;
            public readonly byte[] Buffer;
            public readonly bool[] Has;
            public int FirstChunk;
            public int Received;

            public IncomingFile(string name, int size, string fingerprint)
            {
                Name = name;
                Size = size;
                Fingerprint = fingerprint;
                Buffer = new byte[size];
                Has = new bool[(size + Protocol.SaveChunkBytes - 1) / Protocol.SaveChunkBytes];
            }

            public bool Full
            {
                get { return Received >= Has.Length; }
            }
        }

        private sealed class Incoming
        {
            public readonly string HostFingerprint;
            public readonly List<IncomingFile> Files = new List<IncomingFile>();
            public int TotalBytes;
            public int BytesReceived;
            public float StartedAt;
            public float LastActivityAt;
            public bool Complete;

            /// <summary>Highest contiguous chunk count we have announced to the host.</summary>
            public int AckedChunks;

            public Incoming(string hostFingerprint)
            {
                HostFingerprint = hostFingerprint;
            }

            /// <summary>Chunks in file order; a chunk index addresses this space.</summary>
            public IncomingFile FileFor(int chunk, out int local)
            {
                int start = 0;
                for (int i = 0; i < Files.Count; i++)
                {
                    int span = Files[i].Has.Length;
                    if (chunk >= start && chunk < start + span)
                    {
                        Files[i].FirstChunk = start;
                        local = chunk - start;
                        return Files[i];
                    }
                    start += span;
                }
                local = -1;
                return null;
            }

            public int NextChunk
            {
                get
                {
                    int start = 0;
                    for (int i = 0; i < Files.Count; i++)
                    {
                        for (int c = 0; c < Files[i].Has.Length; c++)
                        {
                            if (!Files[i].Has[c])
                                return start + c;
                        }
                        start += Files[i].Has.Length;
                    }
                    return start;
                }
            }

            /// <summary>Total chunk slots across every file.</summary>
            public int ChunkTotal
            {
                get
                {
                    int total = 0;
                    for (int i = 0; i < Files.Count; i++)
                        total += Files[i].Has.Length;
                    return total;
                }
            }

            public int ContiguousChunks()
            {
                int start = 0;
                for (int i = 0; i < Files.Count; i++)
                {
                    for (int c = 0; c < Files[i].Has.Length; c++)
                    {
                        if (!Files[i].Has[c])
                            return start + c;
                    }
                    start += Files[i].Has.Length;
                }
                return start;
            }
        }

        /// <summary>
        /// One client's transfer. All chunk arithmetic lives in SaveChunker so
        /// it is shared with the tests and cannot drift between sender and
        /// receiver.
        /// </summary>
        private sealed class Outgoing
        {
            public readonly ulong SteamId;
            public readonly SaveChunker Chunker = new SaveChunker();

            public int NextIndex;
            public int WindowStart;
            public bool WaitingAck;
            public float LastSentAt;
            public float StartedAt;
            public int Rounds;

            public Outgoing(ulong steamId)
            {
                SteamId = steamId;
                StartedAt = Time.realtimeSinceStartup;
            }

            public int TotalChunks { get { return Chunker.TotalChunks; } }
            public int TotalBytes { get { return Chunker.TotalBytes; } }
            public IList<ChunkedFile> Files { get { return Chunker.Files; } }
        }
    }
}
