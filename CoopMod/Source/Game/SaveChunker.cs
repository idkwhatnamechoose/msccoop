using System;
using System.Collections.Generic;
using MscCoop.Net;

namespace MscCoop.Game
{
    /// <summary>Bytes of one save file, packed for transfer.</summary>
    internal sealed class ChunkedFile
    {
        public readonly string Name;
        public readonly byte[] Content;
        public readonly string Fingerprint;
        public readonly int FirstChunk;
        public readonly int ChunkCount;

        public ChunkedFile(string name, byte[] content, int firstChunk)
        {
            Name = name;
            Content = content;
            Fingerprint = SaveFiles.Fingerprint(content);
            FirstChunk = firstChunk;
            ChunkCount = (content.Length + Protocol.SaveChunkBytes - 1) / Protocol.SaveChunkBytes;
        }
    }

    /// <summary>
    /// Splits a save slot into fixed-size chunks and maps global chunk indices
    /// back to (file, offset). Pure arithmetic - no Steam, no Unity - so the
    /// reassembly rules can be tested without a running game.
    ///
    /// Chunks never straddle two files: the last chunk of a file carries only
    /// what is left of that file. A receiver can therefore drop any chunk and
    /// ask for exactly that index again.
    /// </summary>
    internal sealed class SaveChunker
    {
        private readonly List<ChunkedFile> files = new List<ChunkedFile>();

        public IList<ChunkedFile> Files { get { return files; } }

        public int TotalChunks { get; private set; }
        public int TotalBytes { get; private set; }

        public void Add(string name, byte[] content)
        {
            if (content == null || content.Length == 0)
                return;
            files.Add(new ChunkedFile(name, content, TotalChunks));
            TotalChunks += files[files.Count - 1].ChunkCount;
            TotalBytes += content.Length;
        }

        /// <summary>Index of the file that owns a chunk, or null when out of range.</summary>
        public ChunkedFile FileFor(int chunk)
        {
            for (int i = files.Count - 1; i >= 0; i--)
            {
                if (chunk >= files[i].FirstChunk)
                    return chunk < files[i].FirstChunk + files[i].ChunkCount ? files[i] : null;
            }
            return null;
        }

        /// <summary>Bytes of one chunk; never reaches past the file's end.</summary>
        public byte[] ChunkAt(int chunk)
        {
            ChunkedFile file = FileFor(chunk);
            if (file == null)
                return null;

            int local = chunk - file.FirstChunk;
            int offset = local * Protocol.SaveChunkBytes;
            int length = Math.Min(Protocol.SaveChunkBytes, file.Content.Length - offset);
            if (length <= 0)
                return null;

            byte[] slice = new byte[length];
            Buffer.BlockCopy(file.Content, offset, slice, 0, length);
            return slice;
        }

        /// <summary>
        /// Reassembles a slot from received chunks. Mirrors what the client
        /// does, minus the network: returns the file bytes, or null when a
        /// file still has holes.
        /// </summary>
        public static byte[] Reassemble(ChunkedFile file, IDictionary<int, byte[]> chunks)
        {
            if (file == null)
                return null;
            byte[] result = new byte[file.Content.Length];
            for (int local = 0; local < file.ChunkCount; local++)
            {
                byte[] chunk;
                if (!chunks.TryGetValue(file.FirstChunk + local, out chunk))
                    return null;

                int offset = local * Protocol.SaveChunkBytes;
                int length = Math.Min(Protocol.SaveChunkBytes, result.Length - offset);
                Buffer.BlockCopy(chunk, 0, result, offset, length);
            }
            return result;
        }
    }
}
