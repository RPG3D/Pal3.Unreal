namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Text;

    public sealed record DffFrame(
        Vec3f Right, Vec3f Up, Vec3f At, Vec3f Position, int Parent, uint MatrixFlags,
        IReadOnlyList<RwbsChunk> Extensions);

    public sealed record DffAtomic(int Frame, int Geometry, uint Flags, IReadOnlyList<RwbsChunk> Extensions);

    /// <summary>
    /// One PLUGIN_USERDATA entry (chunk 0x11f). PAL4 stores hook names in
    /// <see cref="Strings"/> ("hook_RHWeaponShape") and animation keys in
    /// <see cref="Words"/>; both encodings occur on shipped geometry.
    /// </summary>
    public sealed record DffUserDataArray(
        string Name, uint Format, IReadOnlyList<string> Strings, IReadOnlyList<uint> Words);

    public sealed record DffClump(
        IReadOnlyList<DffFrame> Frames, IReadOnlyList<DffGeometry> Geometries, IReadOnlyList<DffAtomic> Atomics,
        IReadOnlyList<int>? BoneFrames = null);

    public sealed class DffGeometry
    {
        public uint Flags { get; init; }
        public uint TriangleCount { get; init; }
        public uint VertexCount { get; init; }
        public List<(ushort A, ushort B, ushort C, ushort Material)> Triangles { get; } = new();
        public List<Vec3f> Vertices { get; } = new();
        public List<Vec3f> Normals { get; } = new();
        public List<uint> VertexColors { get; } = new();
        public List<Vector2[]> TexCoords { get; } = new();
        public IReadOnlyList<DffMaterial> Materials { get; init; } = Array.Empty<DffMaterial>();
        public IReadOnlyList<RwbsChunk> Extensions { get; init; } = Array.Empty<RwbsChunk>();

        /// <summary>Geometry PLUGIN_USERDATA arrays (hook markers, shadow flags).</summary>
        public IReadOnlyList<DffUserDataArray> UserData { get; init; } = Array.Empty<DffUserDataArray>();
    }

    public sealed record DffMaterial(uint Color, string TextureName, string AlphaTextureName,
        string UserDataName, IReadOnlyList<RwbsChunk> Extensions)
    {
        // RenderWare surface coefficients, in the on-disk order.
        public Vector3 SurfaceProperties { get; init; }
    }

    public static class DffReader
    {
        public static IReadOnlyList<DffClump> Read(byte[] data)
        {
            var clumps = new List<DffClump>();
            foreach (RwbsChunk chunk in RwbsReader.ReadChildren(data, 0, data.Length))
            {
                if (chunk.Type == 0x10)
                {
                    clumps.Add(ReadClump(data, chunk));
                }
            }

            if (clumps.Count == 0)
            {
                throw new InvalidDataException("DFF contains no CLUMP");
            }

            return clumps;
        }

        private static DffClump ReadClump(byte[] data, RwbsChunk clump)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, clump.PayloadOffset, clump.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            uint atomicCount = structure.ReadU32();
            structure.ReadU32(); // Light count
            structure.ReadU32(); // Camera count
            structure.RequireEnd();

            RwbsChunk frameList = RwbsReader.RequireChunk(data, header.EndOffset, clump.EndOffset, 0x0e);
            IReadOnlyList<DffFrame> frames = ReadFrames(data, frameList);
            RwbsChunk geometryList = RwbsReader.RequireChunk(data, frameList.EndOffset, clump.EndOffset, 0x1a);

            List<RwbsChunk> geometryChunks = RwbsReader.ReadChildren(data, geometryList);
            var geometryCount = new RwbsPayloadReader(data,
                RwbsReader.RequireChunk(data, geometryList.PayloadOffset, geometryList.EndOffset, 1));
            uint count = geometryCount.ReadU32();
            geometryCount.RequireEnd();
            if (count != geometryChunks.Count - 1)
            {
                throw new InvalidDataException($"Geometry count {count} does not match {geometryList}");
            }

            var geometries = new List<DffGeometry>();
            for (int i = 1; i < geometryChunks.Count; i++)
            {
                RwbsChunk geometry = geometryChunks[i];
                if (geometry.Type != 0xf)
                {
                    throw new InvalidDataException($"Unexpected {geometry} in {geometryList}");
                }

                geometries.Add(ReadGeometry(data, geometry));
            }

            var atomics = new List<DffAtomic>();
            foreach (RwbsChunk chunk in RwbsReader.ReadChildren(data, geometryList.EndOffset, clump.EndOffset))
            {
                if (chunk.Type == 0x14)
                {
                    atomics.Add(ReadAtomic(data, chunk, frames.Count, geometries.Count));
                }
            }

            if (atomicCount != atomics.Count)
            {
                throw new InvalidDataException($"Atomic count {atomicCount} does not match {clump}");
            }

            return new DffClump(frames, geometries, atomics, ReadHanimBoneFrames(data, frames));
        }

        /// <summary>
        /// Maps the HAnim bone order (the order of <c>.anm</c> tracks) to DFF
        /// frames. The hierarchy lists (id, index) pairs; each id also appears
        /// on the frame's 0x11E extension. Non-skinned props can still carry
        /// one hierarchy and are animated by replacing the frame transforms.
        /// Returns null when the clump has no usable single hierarchy.
        /// </summary>
        private static IReadOnlyList<int>? ReadHanimBoneFrames(byte[] data, IReadOnlyList<DffFrame> frames)
        {
            var frameById = new Dictionary<uint, int>();
            (uint Id, uint Index)[]? bones = null;
            for (int frame = 0; frame < frames.Count; frame++)
            {
                RwbsChunk? chunk = null;
                foreach (RwbsChunk extension in frames[frame].Extensions)
                {
                    if (extension.Type == 0x11e)
                    {
                        chunk = extension;
                        break;
                    }
                }

                if (chunk == null)
                {
                    continue;
                }

                var reader = new RwbsPayloadReader(data, chunk);
                reader.ReadU32(); // HAnim version
                uint id = reader.ReadU32();
                uint count = reader.ReadU32();
                if (!frameById.TryAdd(id, frame) && count > 0)
                {
                    return null; // A second hierarchy is either a skinned actor or malformed.
                }

                if (count > 0)
                {
                    if (bones != null || count > 255)
                    {
                        return null;
                    }

                    reader.ReadBytes(8);
                    reader.RequireCount(count, 12);
                    bones = new (uint, uint)[(int)count];
                    for (int i = 0; i < bones.Length; i++)
                    {
                        bones[i] = (reader.ReadU32(), reader.ReadU32());
                        reader.ReadU32(); // Hierarchy flags
                    }
                }

                reader.RequireEnd();
            }

            if (bones == null)
            {
                return null;
            }

            var trackFrames = new int[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i].Index >= bones.Length || !frameById.TryGetValue(bones[i].Id, out trackFrames[i]))
                {
                    return null;
                }
            }

            return trackFrames;
        }

        private static IReadOnlyList<DffFrame> ReadFrames(byte[] data, RwbsChunk frameList)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, frameList.PayloadOffset, frameList.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            uint count = structure.ReadU32();
            structure.RequireCount(count, 56);
            var frames = new List<DffFrame>((int)count);
            int extensionOffset = header.EndOffset;

            for (int i = 0; i < count; i++)
            {
                Vec3f right = structure.ReadVec3();
                Vec3f up = structure.ReadVec3();
                Vec3f at = structure.ReadVec3();
                Vec3f position = structure.ReadVec3();
                int parent = structure.ReadI32();
                uint flags = structure.ReadU32();
                if (parent < -1 || parent >= (int)count)
                {
                    throw new InvalidDataException($"Frame {i} has invalid parent {parent} in {frameList}");
                }

                RwbsChunk extension = RwbsReader.RequireChunk(data, extensionOffset, frameList.EndOffset, 3);
                frames.Add(new DffFrame(right, up, at, position, parent, flags, RwbsReader.ReadChildren(data, extension)));
                extensionOffset = extension.EndOffset;
            }

            structure.RequireEnd();
            if (extensionOffset != frameList.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after frame extensions in {frameList}");
            }

            return frames;
        }

        private static DffAtomic ReadAtomic(byte[] data, RwbsChunk chunk, int frames, int geometries)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, chunk.PayloadOffset, chunk.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            uint frame = structure.ReadU32();
            uint geometry = structure.ReadU32();
            uint flags = structure.ReadU32();
            structure.ReadU32();
            structure.RequireEnd();
            if (frame >= frames || geometry >= geometries)
            {
                throw new InvalidDataException($"Invalid frame {frame} or geometry {geometry} in {chunk}");
            }

            return new DffAtomic((int)frame, (int)geometry, flags, ReadExtensions(data, chunk, header.EndOffset));
        }

        private static DffGeometry ReadGeometry(byte[] data, RwbsChunk chunk)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, chunk.PayloadOffset, chunk.EndOffset, 1);
            RwbsChunk materials = RwbsReader.RequireChunk(data, header.EndOffset, chunk.EndOffset, 8);
            var structure = new RwbsPayloadReader(data, header);
            uint flags = structure.ReadU32();
            uint triangleCount = structure.ReadU32();
            uint vertexCount = structure.ReadU32();
            uint morphCount = structure.ReadU32();

            if ((flags & 0x01000000) != 0)
            {
                throw new InvalidDataException($"Platform-native geometry is unsupported in {chunk}");
            }

            IReadOnlyList<RwbsChunk> extensions = ReadExtensions(data, chunk, materials.EndOffset);
            var geometry = new DffGeometry
            {
                Flags = flags,
                TriangleCount = triangleCount,
                VertexCount = vertexCount,
                Materials = RwbsMaterials.ReadList(data, materials),
                Extensions = extensions,
                UserData = RwbsMaterials.ReadUserDataArrays(data, extensions),
            };

            if ((flags & 8) != 0)
            {
                structure.RequireCount(vertexCount, 4);
                for (int i = 0; i < vertexCount; i++)
                {
                    geometry.VertexColors.Add(structure.ReadU32());
                }
            }

            int uvCount = RwbsReader.GetTexCoordSetCount(flags);
            for (int set = 0; set < uvCount; set++)
            {
                structure.RequireCount(vertexCount, 8);
                var uv = new Vector2[(int)vertexCount];
                for (int i = 0; i < uv.Length; i++)
                {
                    uv[i] = new Vector2(structure.ReadF32(), structure.ReadF32());
                }

                geometry.TexCoords.Add(uv);
            }

            structure.RequireCount(triangleCount, 8);
            for (int i = 0; i < triangleCount; i++)
            {
                ushort b = structure.ReadU16();
                ushort a = structure.ReadU16();
                ushort material = structure.ReadU16();
                ushort c = structure.ReadU16();
                if (a >= vertexCount || b >= vertexCount || c >= vertexCount || material >= geometry.Materials.Count)
                {
                    throw new InvalidDataException($"Invalid triangle {i} in {chunk}");
                }

                geometry.Triangles.Add((a, b, c, material));
            }

            structure.RequireCount(morphCount, 24);
            for (uint i = 0; i < morphCount; i++)
            {
                structure.ReadBytes(16); // Bounding sphere
                bool hasPositions = structure.ReadU32() != 0;
                bool hasNormals = structure.ReadU32() != 0;
                if (hasPositions)
                {
                    ReadMorphVectors(ref structure, vertexCount, i == 0 ? geometry.Vertices : null);
                }

                if (hasNormals)
                {
                    ReadMorphVectors(ref structure, vertexCount, i == 0 ? geometry.Normals : null);
                }
            }

            structure.RequireEnd();
            return geometry;
        }

        private static void ReadMorphVectors(ref RwbsPayloadReader structure, uint count, List<Vec3f>? destination)
        {
            structure.RequireCount(count, 12);
            if (destination == null)
            {
                structure.ReadBytes((int)count * 12);
                return;
            }

            for (int i = 0; i < count; i++)
            {
                destination.Add(structure.ReadVec3());
            }
        }

        private static IReadOnlyList<RwbsChunk> ReadExtensions(byte[] data, RwbsChunk parent, int offset)
        {
            RwbsChunk extension = RwbsReader.RequireChunk(data, offset, parent.EndOffset, 3);
            if (extension.EndOffset != parent.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after {extension} in {parent}");
            }

            return RwbsReader.ReadChildren(data, extension);
        }
    }

    internal static class RwbsMaterials
    {
        private static readonly Encoding AssetEncoding = CreateAssetEncoding();

        public static IReadOnlyList<DffMaterial> ReadList(byte[] data, RwbsChunk list)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, list.PayloadOffset, list.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            uint count = structure.ReadU32();
            structure.RequireCount(count, 4);
            var materials = new List<DffMaterial>((int)count);
            int offset = header.EndOffset;

            for (int i = 0; i < count; i++)
            {
                int shared = structure.ReadI32();
                if (shared == -1)
                {
                    RwbsChunk chunk = RwbsReader.RequireChunk(data, offset, list.EndOffset, 7);
                    materials.Add(ReadMaterial(data, chunk));
                    offset = chunk.EndOffset;
                }
                else if (shared >= 0 && shared < materials.Count)
                {
                    materials.Add(materials[shared]);
                }
                else
                {
                    throw new InvalidDataException($"Invalid shared material index {shared} in {list}");
                }
            }

            structure.RequireEnd();
            if (offset != list.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after materials in {list}");
            }

            return materials;
        }

        private static DffMaterial ReadMaterial(byte[] data, RwbsChunk chunk)
        {
            RwbsChunk header = RwbsReader.RequireChunk(data, chunk.PayloadOffset, chunk.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            structure.ReadU32();
            uint color = structure.ReadU32();
            structure.ReadU32();
            bool textured = structure.ReadU32() != 0;
            var surface = new Vector3(structure.ReadF32(), structure.ReadF32(), structure.ReadF32());
            structure.RequireEnd();

            int offset = header.EndOffset;
            string name = string.Empty;
            string alpha = string.Empty;
            if (textured)
            {
                RwbsChunk texture = RwbsReader.RequireChunk(data, offset, chunk.EndOffset, 6);
                (name, alpha) = ReadTextureNames(data, texture);
                offset = texture.EndOffset;
            }

            RwbsChunk extension = RwbsReader.RequireChunk(data, offset, chunk.EndOffset, 3);
            if (extension.EndOffset != chunk.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after {extension} in {chunk}");
            }

            IReadOnlyList<RwbsChunk> extensions = RwbsReader.ReadChildren(data, extension);
            return new DffMaterial(color, name, alpha, ReadUserDataName(data, extensions), extensions)
                { SurfaceProperties = surface };
        }

        /// <summary>Reads the material's PLUGIN_USERDATA "name" link (the UVA animation key).</summary>
        private static string ReadUserDataName(byte[] data, IReadOnlyList<RwbsChunk> extensions)
        {
            foreach (RwbsChunk extension in extensions)
            {
                if (extension.Type != 0x11F) continue;

                ReadOnlySpan<byte> payload = data.AsSpan(extension.PayloadOffset, extension.PayloadLength);
                int position = 0;
                if (payload.Length < 4) continue;
                uint entries = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                position += 4;
                for (uint i = 0; i < entries; i++)
                {
                    if (!TryReadString(payload, ref position, out string key)) return string.Empty;
                    if (position + 8 > payload.Length) return string.Empty;
                    uint type = BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]);
                    position += 4;
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]);
                    position += 4;
                    for (uint j = 0; j < count; j++)
                    {
                        if (type is 1 or 2)
                        {
                            if (position + 4 > payload.Length) return string.Empty;
                            position += 4;
                            continue;
                        }

                        if (type != 3 || !TryReadString(payload, ref position, out string value))
                        {
                            return string.Empty;
                        }

                        if (string.Equals(key, "name", StringComparison.Ordinal)) return value;
                    }
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Decodes the geometry PLUGIN_USERDATA payload. The layout matches the
        /// material "name" link: count, then per entry a length-prefixed key,
        /// a format word and a value count (format 3 = strings, 1/2 = words).
        /// </summary>
        internal static IReadOnlyList<DffUserDataArray> ReadUserDataArrays(
            byte[] data, IReadOnlyList<RwbsChunk> extensions)
        {
            foreach (RwbsChunk extension in extensions)
            {
                if (extension.Type != 0x11F) continue;
                ReadOnlySpan<byte> payload = data.AsSpan(extension.PayloadOffset, extension.PayloadLength);
                if (payload.Length < 4)
                {
                    throw new InvalidDataException("Truncated DFF user data header.");
                }

                int position = 0;
                uint entries = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                position += 4;
                var arrays = new List<DffUserDataArray>((int)Math.Min(entries, 1024u));
                for (uint i = 0; i < entries; i++)
                {
                    if (!TryReadString(payload, ref position, out string key) ||
                        position + 8 > payload.Length)
                    {
                        throw new InvalidDataException("Truncated DFF user data entry.");
                    }

                    uint format = BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]);
                    position += 4;
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]);
                    position += 4;
                    if (count > 65536)
                    {
                        throw new InvalidDataException("DFF user data value count is out of range.");
                    }

                    var strings = new List<string>();
                    var words = new List<uint>();
                    if (format == 3)
                    {
                        for (uint j = 0; j < count; j++)
                        {
                            if (!TryReadString(payload, ref position, out string value))
                            {
                                throw new InvalidDataException("Truncated DFF user data string.");
                            }

                            strings.Add(value);
                        }
                    }
                    else if (format is 1 or 2)
                    {
                        if (position + (long)count * 4 > payload.Length)
                        {
                            throw new InvalidDataException("Truncated DFF user data words.");
                        }

                        for (uint j = 0; j < count; j++)
                        {
                            words.Add(BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]));
                            position += 4;
                        }
                    }
                    else
                    {
                        throw new InvalidDataException($"Unsupported DFF user data format {format}.");
                    }

                    arrays.Add(new DffUserDataArray(key, format, strings, words));
                }

                if (position != payload.Length)
                {
                    throw new InvalidDataException("Unexpected data after DFF user data arrays.");
                }

                return arrays;
            }

            return Array.Empty<DffUserDataArray>();
        }

        private static bool TryReadString(ReadOnlySpan<byte> payload, ref int position, out string value)
        {
            value = string.Empty;
            if (position < 0 || (long)position + 4 > payload.Length) return false;
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(payload[position..]);
            position += 4;
            // File-controlled length: compare in long/narrowed form, never in
            // checked int arithmetic (0xFFFFFFFF/0x7FFFFFFF must not throw).
            if (length > (uint)(payload.Length - position)) return false;
            value = AssetEncoding.GetString(payload.Slice(position, (int)length)).TrimEnd('\0');
            position += (int)length;
            return true;
        }

        internal static (string Name, string Alpha) ReadTextureNames(byte[] data, RwbsChunk texture)
        {
            RwbsChunk sampler = RwbsReader.RequireChunk(data, texture.PayloadOffset, texture.EndOffset, 1);
            if (sampler.PayloadLength != 4)
            {
                throw new InvalidDataException($"Expected a 4-byte sampler in {texture}");
            }

            RwbsChunk name = RwbsReader.RequireChunk(data, sampler.EndOffset, texture.EndOffset, 2);
            RwbsChunk alpha = RwbsReader.RequireChunk(data, name.EndOffset, texture.EndOffset, 2);
            RwbsChunk extension = RwbsReader.RequireChunk(data, alpha.EndOffset, texture.EndOffset, 3);
            if (extension.EndOffset != texture.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after {extension} in {texture}");
            }

            return (ReadName(data, name), ReadName(data, alpha));
        }

        private static string ReadName(byte[] data, RwbsChunk chunk)
        {
            ReadOnlySpan<byte> bytes = data.AsSpan(chunk.PayloadOffset, chunk.PayloadLength);
            int nul = bytes.IndexOf((byte)0);
            return AssetEncoding.GetString(nul >= 0 ? bytes[..nul] : bytes);
        }

        private static Encoding CreateAssetEncoding()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }
    }
}
