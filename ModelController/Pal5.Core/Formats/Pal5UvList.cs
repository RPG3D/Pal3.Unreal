namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Archive;

    public sealed class Pal5UvFrame
    {
        public float U0 { get; init; }
        public float U1 { get; init; }
        public float V0 { get; init; }
        public float V1 { get; init; }
        public string Atlas { get; init; } = string.Empty;
    }

    public sealed class Pal5UvEntry
    {
        public List<Pal5UvFrame> Frames { get; } = new();
    }

    /// <summary>
    /// PAL5 <c>Config/uvlist.tb</c> foliage-card UV table. A DFF leaf card
    /// tagged <c>{t&lt;id&gt;}</c> binds <c>entries[id - 1]</c> (verified
    /// against the original D3D9 stream); the index table is a 12-byte
    /// <c>(id, offset, length)</c> array immediately before the 4-byte trailer.
    /// </summary>
    public sealed class Pal5UvList
    {
        private const int HeaderLength = 0x10;
        private const int IndexEntryLength = 12;
        private const int TrailerLength = 4;

        private readonly Dictionary<uint, Pal5UvEntry> _entries = new();

        public IReadOnlyDictionary<uint, Pal5UvEntry> Entries => _entries;

        public static Pal5UvList Load(Pal5Vfs vfs)
        {
            string path = "/Config/uvlist.tb";
            if (!vfs.Exists(path)) return new Pal5UvList();
            return Read(vfs.ReadAllBytes(path));
        }

        public static Pal5UvList Read(byte[] raw)
        {
            var list = new Pal5UvList();
            if (raw.Length < HeaderLength + TrailerLength) return list;
            if (raw[0] != (byte)'U' || raw[1] != (byte)'V' || raw[2] != (byte)'L' || raw[3] != 0) return list;

            int indexStart = LocateIndex(raw, out int indexEnd);
            if (indexStart < 0) return list;

            for (int offset = indexStart; offset + IndexEntryLength <= indexEnd; offset += IndexEntryLength)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset));
                int recordOffset = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 4));
                int recordLength = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 8));
                if (recordOffset < HeaderLength || recordLength <= 0 || recordOffset + recordLength > raw.Length) continue;
                Pal5UvEntry? entry = ParseRecord(raw, recordOffset, recordLength);
                if (entry != null) list._entries.TryAdd(id, entry);
            }

            return list;
        }

        /// <summary>Card tag lookup with the original engine's -1 offset.</summary>
        public Pal5UvFrame? ResolveCard(uint tag)
        {
            if (!_entries.TryGetValue(tag - 1, out Pal5UvEntry? entry) && !_entries.TryGetValue(tag, out entry))
            {
                return null;
            }

            return entry.Frames.Count > 0 ? entry.Frames[0] : null;
        }

        private static int LocateIndex(byte[] raw, out int indexEnd)
        {
            indexEnd = raw.Length - TrailerLength;
            if (indexEnd < HeaderLength + IndexEntryLength) return -1;

            // The tail index is not strictly sorted by id (entries are grouped
            // by record order and the ids jump between groups), so walk back
            // by validity only: a plausible id plus a record range that ends
            // before the index itself. This recovers all 3491 shipped entries
            // instead of the last sorted run of 10.
            int start = indexEnd - IndexEntryLength;
            while (start >= HeaderLength)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(start));
                int recordOffset = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(start + 4));
                int recordLength = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(start + 8));
                if (id == 0 || id > 200000 || recordOffset < HeaderLength ||
                    recordLength <= 0 || recordLength >= (1 << 20) ||
                    recordOffset + recordLength > start)
                {
                    break;
                }

                start -= IndexEntryLength;
            }

            return start + IndexEntryLength;
        }

        private static bool IsValidEntry(byte[] raw, int offset, int end)
        {
            if (offset < HeaderLength || offset + IndexEntryLength > end) return false;
            int recordOffset = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 4));
            int recordLength = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 8));
            return recordOffset >= HeaderLength && recordOffset + recordLength <= raw.Length &&
                   recordLength is > 0 and < (1 << 20);
        }

        private static Pal5UvEntry? ParseRecord(byte[] raw, int offset, int length)
        {
            var record = raw.AsSpan(offset, length);
            if (record.Length < 16) return null;
            uint frameCount = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            uint stringCount = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            if (frameCount == 0 || frameCount > 256 || frameCount != stringCount) return null;

            int cursor = 16;
            if (cursor + (int)frameCount * 24 > record.Length) return null;
            var rectangles = new (float U0, float U1, float V0, float V1)[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                rectangles[i] = (
                    Pal.Compat.MathUtil.ReadSingleLittleEndian(record[cursor..]),
                    Pal.Compat.MathUtil.ReadSingleLittleEndian(record[(cursor + 4)..]),
                    Pal.Compat.MathUtil.ReadSingleLittleEndian(record[(cursor + 8)..]),
                    Pal.Compat.MathUtil.ReadSingleLittleEndian(record[(cursor + 12)..]));
                cursor += 24;
            }

            var entry = new Pal5UvEntry();
            for (int i = 0; i < stringCount; i++)
            {
                if (cursor + 8 > record.Length) return null;
                cursor += 4; // per-frame tag
                int stringLength = BinaryPrimitives.ReadInt32LittleEndian(record[cursor..]);
                cursor += 4;
                if (stringLength < 0 || cursor + stringLength > record.Length) return null;
                string atlas = Pal5Gbk.Decode(record.Slice(cursor, stringLength)).Split('\0')[0];
                cursor += stringLength;
                var uv = rectangles[i];
                entry.Frames.Add(new Pal5UvFrame
                {
                    U0 = uv.U0,
                    U1 = uv.U1,
                    V0 = uv.V0,
                    V1 = uv.V1,
                    Atlas = atlas,
                });
            }

            return entry;
        }
    }
}
