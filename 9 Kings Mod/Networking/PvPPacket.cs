using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace _9_Kings_Mod.Networking
{
    public enum PvPPacketType : byte
    {
        Ping = 1,
        Pong = 2,
        Handshake = 3,
        KingSelected = 4,
        ReadyState = 5,
        KingdomSnapshot = 6,
        BattleResult = 7,
        ChatMessage = 8,
        Disconnect = 9,
        MatchConfig = 10,
        MatchForfeit = 11,
        RematchReady = 12
    }

    [Flags]
    public enum PvPPacketFlags : byte
    {
        None = 0,
        GZipCompressed = 1 << 0
    }

    public readonly struct PvPPacket
    {
        public PvPPacketType Type { get; }
        public uint SequenceId { get; }
        public byte[] Payload { get; }

        public PvPPacket(PvPPacketType type, uint sequenceId, byte[] payload)
        {
            Type = type;
            SequenceId = sequenceId;
            Payload = payload ?? Array.Empty<byte>();
        }

        public string GetPayloadAsUtf8() => Encoding.UTF8.GetString(Payload);
    }

    /// <summary>
    /// Binary wire framing with optional GZip compression and automatic chunking/reassembly.
    /// Wire header (16 bytes, little-endian):
    ///   [0..1]   Magic ('9', 'K')
    ///   [2]      ProtocolVersion (1)
    ///   [3]      PvPPacketType
    ///   [4]      PvPPacketFlags
    ///   [5]      Reserved (0)
    ///   [6..7]   ChunkIndex (ushort)
    ///   [8..9]   TotalChunks (ushort)
    ///   [10..13] SequenceId (uint)
    ///   [14..15] ChunkPayloadLength (ushort)
    ///   [16..]   Chunk payload bytes
    /// </summary>
    public static class PvPPacketCodec
    {
        private const byte Magic0 = (byte)'9';
        private const byte Magic1 = (byte)'K';
        public const byte ProtocolVersion = 1;
        public const int HeaderSize = 16;

        // Keep individual Steam P2P chunks well under 64 KB for smooth reliable delivery
        public const int MaxChunkPayloadBytes = 48 * 1024;
        public const int MaxWireFrameBytes = HeaderSize + MaxChunkPayloadBytes;
        public const int MaxChunksPerPacket = 16;                  // 768 KB max wire size
        public const int MaxDecompressedPayloadBytes = 512 * 1024; // 512 KB GZip bomb cap (snapshots are ~25 KB)

        public static List<byte[]> Encode(PvPPacketType type, uint sequenceId, byte[] payload, bool compress = false)
        {
            payload ??= Array.Empty<byte>();
            var flags = PvPPacketFlags.None;
            byte[] wireData = payload;

            if (compress && payload.Length > 64)
            {
                byte[] compressed = GZipCompress(payload);
                if (compressed.Length < payload.Length)
                {
                    wireData = compressed;
                    flags |= PvPPacketFlags.GZipCompressed;
                }
            }

            int totalChunks = Math.Max(1, (wireData.Length + MaxChunkPayloadBytes - 1) / MaxChunkPayloadBytes);
            if (totalChunks > ushort.MaxValue)
                throw new InvalidOperationException($"Payload too large ({wireData.Length} bytes).");

            var frames = new List<byte[]>(totalChunks);
            for (int chunkIndex = 0; chunkIndex < totalChunks; chunkIndex++)
            {
                int offset = chunkIndex * MaxChunkPayloadBytes;
                int chunkLen = Math.Min(MaxChunkPayloadBytes, wireData.Length - offset);

                byte[] frame = new byte[HeaderSize + chunkLen];
                frame[0] = Magic0;
                frame[1] = Magic1;
                frame[2] = ProtocolVersion;
                frame[3] = (byte)type;
                frame[4] = (byte)flags;
                frame[5] = 0;
                WriteUInt16(frame, 6, (ushort)chunkIndex);
                WriteUInt16(frame, 8, (ushort)totalChunks);
                WriteUInt32(frame, 10, sequenceId);
                WriteUInt16(frame, 14, (ushort)chunkLen);

                if (chunkLen > 0)
                    Buffer.BlockCopy(wireData, offset, frame, HeaderSize, chunkLen);

                frames.Add(frame);
            }

            return frames;
        }

        public static bool TryDecodeHeader(
            byte[] frame,
            int frameLength,
            out PvPPacketType type,
            out PvPPacketFlags flags,
            out ushort chunkIndex,
            out ushort totalChunks,
            out uint sequenceId,
            out int payloadLength)
        {
            type = default;
            flags = default;
            chunkIndex = 0;
            totalChunks = 0;
            sequenceId = 0;
            payloadLength = 0;

            if (frame == null || frameLength < HeaderSize) return false;
            if (frame[0] != Magic0 || frame[1] != Magic1) return false;
            if (frame[2] != ProtocolVersion) return false;

            byte rawType = frame[3];
            if (rawType < (byte)PvPPacketType.Ping || rawType > (byte)PvPPacketType.RematchReady)
                return false;

            type = (PvPPacketType)rawType;
            flags = (PvPPacketFlags)frame[4];
            chunkIndex = ReadUInt16(frame, 6);
            totalChunks = ReadUInt16(frame, 8);
            sequenceId = ReadUInt32(frame, 10);
            payloadLength = ReadUInt16(frame, 14);

            if (totalChunks == 0 || totalChunks > MaxChunksPerPacket || chunkIndex >= totalChunks) return false;
            if (payloadLength > MaxChunkPayloadBytes) return false;
            if (HeaderSize + payloadLength > frameLength) return false;
            return true;
        }

        public static byte[] GZipCompress(byte[] input)
        {
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(input, 0, input.Length);
            }
            return ms.ToArray();
        }

        public static bool TryGZipDecompress(byte[] input, out byte[] output)
        {
            output = null;
            if (input == null || input.Length == 0)
            {
                output = Array.Empty<byte>();
                return true;
            }

            try
            {
                using var src = new MemoryStream(input);
                using var gzip = new GZipStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                byte[] buf = new byte[8192];
                int totalRead = 0;

                while (true)
                {
                    int read = gzip.Read(buf, 0, buf.Length);
                    if (read <= 0) break;

                    totalRead += read;
                    if (totalRead > MaxDecompressedPayloadBytes)
                    {
                        Plugin.Log?.LogWarning($"[PvP] Dropped oversized compressed packet (> {MaxDecompressedPayloadBytes} bytes).");
                        return false;
                    }
                    dst.Write(buf, 0, read);
                }

                output = dst.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvP] Dropped corrupt GZip packet: {ex.Message}");
                return false;
            }
        }

        private static void WriteUInt16(byte[] buf, int offset, ushort val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
        }

        private static ushort ReadUInt16(byte[] buf, int offset) =>
            (ushort)(buf[offset] | (buf[offset + 1] << 8));

        private static void WriteUInt32(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
            buf[offset + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static uint ReadUInt32(byte[] buf, int offset) =>
            (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
    }

    /// <summary>
    /// Reassembles single-chunk and multi-chunk PvPPacket frames per sender.
    /// </summary>
    public sealed class PvPPacketReassembler
    {
        private sealed class PendingMessage
        {
            public PvPPacketType Type;
            public PvPPacketFlags Flags;
            public uint SequenceId;
            public byte[][] Chunks;
            public int ReceivedCount;
            public DateTime CreatedUtc;
        }

        private const int MaxPendingMessages = 16;

        private readonly Dictionary<(ulong Sender, uint SequenceId), PendingMessage> _pending = new();

        public bool TryAcceptFrame(ulong senderSteamId, byte[] frame, int frameLength, out PvPPacket completedPacket)
        {
            completedPacket = default;

            if (!PvPPacketCodec.TryDecodeHeader(
                frame,
                frameLength,
                out var type,
                out var flags,
                out var chunkIndex,
                out var totalChunks,
                out var sequenceId,
                out var payloadLen))
            {
                return false;
            }

            // Fast path: single-chunk message
            if (totalChunks == 1)
            {
                byte[] raw = new byte[payloadLen];
                if (payloadLen > 0)
                    Buffer.BlockCopy(frame, PvPPacketCodec.HeaderSize, raw, 0, payloadLen);

                byte[] finalPayload;
                if ((flags & PvPPacketFlags.GZipCompressed) != 0)
                {
                    if (!PvPPacketCodec.TryGZipDecompress(raw, out finalPayload))
                        return false;
                }
                else
                {
                    finalPayload = raw;
                }

                completedPacket = new PvPPacket(type, sequenceId, finalPayload);
                return true;
            }

            var key = (senderSteamId, sequenceId);
            if (!_pending.TryGetValue(key, out var msg))
            {
                if (_pending.Count >= MaxPendingMessages)
                {
                    PruneStale(TimeSpan.FromSeconds(10));
                    if (_pending.Count >= MaxPendingMessages)
                    {
                        Plugin.Log?.LogWarning($"[PvP] Dropped chunked packet seq={sequenceId}: pending reassembly buffer full.");
                        return false;
                    }
                }

                msg = new PendingMessage
                {
                    Type = type,
                    Flags = flags,
                    SequenceId = sequenceId,
                    Chunks = new byte[totalChunks][],
                    ReceivedCount = 0,
                    CreatedUtc = DateTime.UtcNow
                };
                _pending[key] = msg;
            }

            if (msg.Chunks.Length != totalChunks || msg.Type != type || msg.Flags != flags)
                return false;

            if (msg.Chunks[chunkIndex] == null)
            {
                byte[] chunk = new byte[payloadLen];
                if (payloadLen > 0)
                    Buffer.BlockCopy(frame, PvPPacketCodec.HeaderSize, chunk, 0, payloadLen);
                msg.Chunks[chunkIndex] = chunk;
                msg.ReceivedCount++;
            }

            if (msg.ReceivedCount < totalChunks)
                return false;

            _pending.Remove(key);

            int totalSize = 0;
            for (int i = 0; i < msg.Chunks.Length; i++)
                totalSize += msg.Chunks[i].Length;

            if (totalSize > PvPPacketCodec.MaxDecompressedPayloadBytes)
            {
                Plugin.Log?.LogWarning($"[PvP] Dropped oversized multi-chunk packet ({totalSize} bytes).");
                return false;
            }

            byte[] combined = new byte[totalSize];
            int writePos = 0;
            for (int i = 0; i < msg.Chunks.Length; i++)
            {
                Buffer.BlockCopy(msg.Chunks[i], 0, combined, writePos, msg.Chunks[i].Length);
                writePos += msg.Chunks[i].Length;
            }

            byte[] payload;
            if ((msg.Flags & PvPPacketFlags.GZipCompressed) != 0)
            {
                if (!PvPPacketCodec.TryGZipDecompress(combined, out payload))
                    return false;
            }
            else
            {
                payload = combined;
            }

            completedPacket = new PvPPacket(msg.Type, msg.SequenceId, payload);
            return true;
        }

        public void PruneStale(TimeSpan maxAge)
        {
            if (_pending.Count == 0) return;
            var now = DateTime.UtcNow;
            List<(ulong, uint)> toRemove = null;
            foreach (var kv in _pending)
            {
                if (now - kv.Value.CreatedUtc > maxAge)
                {
                    toRemove ??= new List<(ulong, uint)>();
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    _pending.Remove(toRemove[i]);
            }
        }

        public void Clear() => _pending.Clear();
    }
}

