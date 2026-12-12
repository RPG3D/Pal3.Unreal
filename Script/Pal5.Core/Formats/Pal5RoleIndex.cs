namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Archive;

    /// <summary>One <c>role_0N.bin</c> asset entry (model path + folder).</summary>
    public sealed record Pal5AssetItem(uint Id, string FilePath, string Folder)
    {
        public string UvAnimationPath { get; init; } = string.Empty;
        public string? PropAnimationPath { get; internal set; }
        public string NormalizedPath => FilePath.Replace('\\', '/');
    }

    /// <summary>
    /// PAL5 <c>Config/role_00.bin</c> .. <c>role_05.bin</c> asset index.
    /// Version 105 ends with two tables of (id, offset, size), first the
    /// models and then the animation groups. Model records are variable length.
    /// </summary>
    public sealed class Pal5RoleIndex
    {
        private readonly Dictionary<uint, Pal5AssetItem> _byId = new();
        private readonly Dictionary<(string Folder, int AnimationId), string> _animations = new();

        public IReadOnlyDictionary<uint, Pal5AssetItem> Items => _byId;
        public IReadOnlyDictionary<(string Folder, int AnimationId), string> Animations => _animations;

        public static Pal5RoleIndex Load(Pal5Vfs vfs)
        {
            var index = new Pal5RoleIndex();
            for (int i = 0; i <= 5; i++)
            {
                string path = $"/Config/role_0{i}.bin";
                if (!vfs.Exists(path)) continue;
                byte[] data = vfs.ReadAllBytes(path);
                index.ParseFile(data);
                index.ScanAnimations(data);
            }

            return index;
        }

        public Pal5AssetItem? Find(uint id) => _byId.TryGetValue(id, out Pal5AssetItem? item) ? item : null;

        public string? AnimationPath(uint modelId, int animationId)
        {
            Pal5AssetItem? item = Find(modelId);
            if (item == null) return null;
            string folder = FolderOf(item.NormalizedPath);
            return _animations.TryGetValue((folder.ToLowerInvariant(), animationId), out string? path) ? path : null;
        }

        private void ParseFile(byte[] data)
        {
            if (data.Length < 28 || BitConverter.ToUInt32(data) != 0x87654321)
                throw new InvalidDataException("Invalid PAL5 role header");
            if (BitConverter.ToUInt32(data, 4) < 105) return;
            uint models = BitConverter.ToUInt32(data, 8);
            uint groups = BitConverter.ToUInt32(data, 12);
            uint table = BitConverter.ToUInt32(data, 24);
            if (table < 28 || table + 12UL * (models + (ulong)groups) > (ulong)data.Length)
                throw new InvalidDataException("Invalid PAL5 role index bounds");

            int offset = (int)table;
            for (uint i = 0; i < models + groups; i++)
            {
                uint id = ReadU32(data, ref offset);
                uint start = ReadU32(data, ref offset);
                uint length = ReadU32(data, ref offset);
                if (start < 28 || (ulong)start + length > table) continue;
                ReadOnlySpan<byte> record = data.AsSpan((int)start, (int)length);
                if (i >= models)
                {
                    // Several props share a folder and animation number. Bind
                    // single-clip groups by asset id rather than folder.
                    if (record.Length <= 44 || BinaryPrimitives.ReadUInt32LittleEndian(record) != 1 ||
                        Find(id) is not { } item) continue;
                    record = record[44..];
                    string path = ReadString(ref record).Replace('\\', '/');
                    if (path.Equals(Path.ChangeExtension(item.NormalizedPath, ".anm"), StringComparison.OrdinalIgnoreCase))
                        item.PropAnimationPath = path;
                    continue;
                }

                if (record.Length < 84 || BinaryPrimitives.ReadUInt32LittleEndian(record) != id) continue;
                uint links = BinaryPrimitives.ReadUInt32LittleEndian(record[80..]);
                if (links > (record.Length - 84) / 28) continue;
                record = record[(84 + (int)links * 28)..];
                string filePath = ReadString(ref record);
                string folder = ReadString(ref record);
                ReadString(ref record);
                string uv = ReadString(ref record).Replace('\\', '/');
                if (filePath.Length != 0)
                    _byId.TryAdd(id, new Pal5AssetItem(id, filePath, folder) { UvAnimationPath = uv });
            }
        }

        private static string ReadString(ref ReadOnlySpan<byte> record)
        {
            int end = record.IndexOf((byte)0);
            if (end < 0) return string.Empty;
            string value = Pal5Gbk.Decode(record[..end]);
            record = record[(end + 1)..];
            return value;
        }

        /// <summary>
        /// The role tables interleave scripted animation bindings:
        /// a GBK path ending in <c>.anm</c> followed by the LE32 animation id.
        /// </summary>
        private void ScanAnimations(byte[] data)
        {
            byte[] marker = ".anm\0"u8.ToArray();
            int position = 0;
            while ((position = IndexOf(data, marker, position)) >= 0)
            {
                int pathEnd = position + 4; // just before the NUL
                int pathStart = position;
                while (pathStart > 0 && data[pathStart - 1] != 0) pathStart--;

                int idOffset = position + marker.Length;
                if (idOffset + 4 > data.Length)
                {
                    position += marker.Length;
                    continue;
                }

                string path = Pal5Gbk.Decode(data, pathStart, pathEnd - pathStart);
                int animationId = BitConverter.ToInt32(data, idOffset);
                position = idOffset + 4;
                if (animationId is < 0 or > 2000) continue;

                int root = FindAnimationRoot(path);
                if (root < 0) continue;
                string normalized = path[root..].Replace('\\', '/');
                int slash = normalized.LastIndexOf('/');
                if (slash <= 0) continue;
                string folder = normalized[..slash].ToLowerInvariant();
                _animations.TryAdd((folder, animationId), normalized);
            }
        }

        private static int FindAnimationRoot(string path)
        {
            int best = -1;
            foreach (string root in new[]
                     {
                         "NpcP5\\", "MonsterP5\\", "Effect\\", "BuildingP5\\",
                         "ArmsP5\\", "BattleP5\\", "UI\\", "Npc\\",
                     })
            {
                int at = path.IndexOf(root, StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && (best < 0 || at < best)) best = at;
            }

            return best;
        }

        private static string FolderOf(string normalizedPath)
        {
            int slash = normalizedPath.LastIndexOf('/');
            return slash <= 0 ? string.Empty : normalizedPath[..slash];
        }

        private static uint ReadU32(byte[] data, ref int offset)
        {
            uint value = BitConverter.ToUInt32(data, offset);
            offset += 4;
            return value;
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int start)
        {
            for (int i = start; i <= haystack.Length - needle.Length; i++)
            {
                if (haystack[i] != needle[0]) continue;
                int j = 1;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }

            return -1;
        }
    }
}
