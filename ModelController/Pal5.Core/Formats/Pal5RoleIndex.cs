namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Archive;

    public sealed record Pal5AnimationBinding(string Path, float Start, float End, float Speed, bool Loop);

    /// <summary>One <c>role_0N.bin</c> asset entry (model path + folder).</summary>
    public sealed record Pal5AssetItem(uint Id, string FilePath, string Folder)
    {
        public string UvAnimationPath { get; init; } = string.Empty;
        public string? PropAnimationPath { get; internal set; }
        public Pal5AnimationBinding? PropAnimation { get; internal set; }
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
        private readonly Dictionary<(uint ModelId, int AnimationId), Pal5AnimationBinding> _animations = new();

        public IReadOnlyDictionary<uint, Pal5AssetItem> Items => _byId;
        public IReadOnlyDictionary<(uint ModelId, int AnimationId), Pal5AnimationBinding> Animations => _animations;

        public static Pal5RoleIndex Load(Pal5Vfs vfs)
        {
            var index = new Pal5RoleIndex();
            for (int i = 0; i <= 5; i++)
            {
                string path = $"/Config/role_0{i}.bin";
                if (!vfs.Exists(path)) continue;
                byte[] data = vfs.ReadAllBytes(path);
                index.ParseFile(data);
            }

            return index;
        }

        public Pal5AssetItem? Find(uint id) => _byId.TryGetValue(id, out Pal5AssetItem? item) ? item : null;

        public Pal5AnimationBinding? Animation(uint modelId, int animationId) =>
            _animations.GetValueOrDefault((modelId, animationId));

        public string? AnimationPath(uint modelId, int animationId) => Animation(modelId, animationId)?.Path;

        // The action id precedes its path. The next word after the path belongs
        // to the next record (or the group's trailer). Folders are not unique.
        private void ReadAnimations(uint modelId, ReadOnlySpan<byte> group)
        {
            if (group.Length < 4) return;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(group);
            group = group[4..];
            for (uint i = 0; i < count; i++)
            {
                if (group.Length < 41) break;
                int id = BinaryPrimitives.ReadInt32LittleEndian(group);
                float start = Pal.Compat.MathUtil.ReadSingleLittleEndian(group[8..]);
                float end = Pal.Compat.MathUtil.ReadSingleLittleEndian(group[12..]);
                float speed = Pal.Compat.MathUtil.ReadSingleLittleEndian(group[28..]);
                bool loop = BinaryPrimitives.ReadUInt32LittleEndian(group[32..]) == 0;
                group = group[40..];
                string path = ReadString(ref group).Replace('\\', '/');
                if (path.Length == 0) break;
                if (!float.IsFinite(start) || start < 0) start = 0;
                if (!float.IsFinite(end) || end <= start) end = start;
                if (!float.IsFinite(speed) || speed <= 0) speed = 1;
                var binding = new Pal5AnimationBinding(path, start, end, speed, loop);
                _animations.TryAdd((modelId, id), binding);
                if (count == 1 && Find(modelId) is { } item &&
                    path.Equals(Path.ChangeExtension(item.NormalizedPath, ".anm"), StringComparison.OrdinalIgnoreCase))
                {
                    item.PropAnimationPath = path;
                    item.PropAnimation = binding;
                }
            }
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
                    ReadAnimations(id, record);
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

        private static uint ReadU32(byte[] data, ref int offset)
        {
            uint value = BitConverter.ToUInt32(data, offset);
            offset += 4;
            return value;
        }
    }
}
