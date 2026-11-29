namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;

    public sealed record BspMaterial(DffMaterial Surface, string LightmapName);

    public sealed record BspSector(
        Vec3f[] Vertices, Vec3f[] Normals, uint[] VertexColors, Vector2[][] TexCoords,
        (int A, int B, int C, int Material)[] Triangles);

    public sealed record BspWorld(uint Flags, int PlaneCount,
        IReadOnlyList<BspMaterial> Materials, IReadOnlyList<BspSector> Sectors);

    public readonly record struct BspLightmapSettings(Vector3 Tint, float Intensity)
    {
        public static BspLightmapSettings Identity => new(Vector3.One, 1f);

        public static BspLightmapSettings Read(byte[] data)
        {
            if (data.Length != 16)
            {
                throw new InvalidDataException($"Expected a 16-byte PAL4 lightmap configuration, got {data.Length}");
            }

            float r = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(0, 4));
            float g = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(4, 4));
            float b = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(8, 4));
            float intensity = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(12, 4));
            if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b) || !float.IsFinite(intensity))
            {
                throw new InvalidDataException("PAL4 lightmap configuration contains a non-finite value");
            }

            // M01/1 uses 0 to leave the baked lighting intensity unscaled.
            return new BspLightmapSettings(new Vector3(r, g, b), intensity == 0 ? 1f : intensity);
        }
    }

    public static class BspReader
    {
        public static BspWorld Read(byte[] data)
        {
            RwbsChunk world = RwbsReader.RequireChunk(data, 0, data.Length, 0xb);
            if (world.EndOffset != data.Length)
            {
                throw new InvalidDataException("Unexpected data after BSP world");
            }

            RwbsChunk header = RwbsReader.RequireChunk(data, world.PayloadOffset, world.EndOffset, 1);
            var structure = new RwbsPayloadReader(data, header);
            uint rootType = structure.ReadU32() == 0 ? 0xau : 9u;
            structure.ReadBytes(12); // World origin
            uint triangleCount = structure.ReadU32();
            uint vertexCount = structure.ReadU32();
            uint planeCount = structure.ReadU32();
            uint sectorCount = structure.ReadU32();
            structure.ReadU32();
            uint flags = structure.ReadU32();
            structure.ReadBytes(24); // Bounds
            structure.RequireEnd();

            RwbsChunk materialList = RwbsReader.RequireChunk(data, header.EndOffset, world.EndOffset, 8);
            var materials = new List<BspMaterial>();
            foreach (DffMaterial material in RwbsMaterials.ReadList(data, materialList))
            {
                materials.Add(new BspMaterial(material, ReadLightmapName(data, material)));
            }

            RwbsChunk root = RwbsReader.RequireChunk(data, materialList.EndOffset, world.EndOffset, rootType);
            RwbsChunk extension = RwbsReader.RequireChunk(data, root.EndOffset, world.EndOffset, 3);
            if (extension.EndOffset != world.EndOffset)
            {
                throw new InvalidDataException($"Unexpected data after {extension} in {world}");
            }

            var sectors = new List<BspSector>();
            var pending = new Stack<RwbsChunk>();
            pending.Push(root);
            int planes = 0;
            long vertices = 0;
            long triangles = 0;
            while (pending.TryPop(out RwbsChunk? chunk))
            {
                RwbsChunk payload = RwbsReader.RequireChunk(data, chunk.PayloadOffset, chunk.EndOffset, 1);
                if (chunk.Type == 9)
                {
                    BspSector sector = ReadSector(data, payload, flags, materials.Count);
                    RwbsChunk sectorExtension = RwbsReader.RequireChunk(data, payload.EndOffset, chunk.EndOffset, 3);
                    if (sectorExtension.EndOffset != chunk.EndOffset)
                    {
                        throw new InvalidDataException($"Unexpected data after {sectorExtension} in {chunk}");
                    }

                    sectors.Add(sector);
                    vertices += sector.Vertices.Length;
                    triangles += sector.Triangles.Length;
                }
                else
                {
                    var plane = new RwbsPayloadReader(data, payload);
                    plane.ReadBytes(8); // Split axis and value
                    uint left = plane.ReadU32() != 0 ? 9u : 0xau;
                    uint right = plane.ReadU32() != 0 ? 9u : 0xau;
                    plane.ReadBytes(8); // Split interval
                    plane.RequireEnd();
                    RwbsChunk first = RwbsReader.RequireChunk(data, payload.EndOffset, chunk.EndOffset, left);
                    RwbsChunk second = RwbsReader.RequireChunk(data, first.EndOffset, chunk.EndOffset, right);
                    if (second.EndOffset != chunk.EndOffset)
                    {
                        throw new InvalidDataException($"Unexpected data after plane children in {chunk}");
                    }

                    pending.Push(second);
                    pending.Push(first);
                    planes++;
                }
            }

            if (planes != planeCount || sectors.Count != sectorCount ||
                vertices != vertexCount || triangles != triangleCount)
            {
                throw new InvalidDataException(
                    $"BSP counts differ from WORLD: {planes}/{planeCount} planes, {sectors.Count}/{sectorCount} sectors, " +
                    $"{vertices}/{vertexCount} vertices, {triangles}/{triangleCount} triangles");
            }

            return new BspWorld(flags, planes, materials, sectors);
        }

        private static BspSector ReadSector(byte[] data, RwbsChunk chunk, uint flags, int materialCount)
        {
            var structure = new RwbsPayloadReader(data, chunk);
            uint materialBase = structure.ReadU32();
            uint triangleCount = structure.ReadU32();
            uint vertexCount = structure.ReadU32();
            structure.ReadBytes(32); // Bounds and reserved fields
            structure.RequireCount(vertexCount, 12);
            var vertices = new Vec3f[(int)vertexCount];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = structure.ReadVec3();
            }

            // In the Steam BSP sectors the packed normals precede prelight colors.
            Vec3f[] normals = Array.Empty<Vec3f>();
            if ((flags & 0x10) != 0)
            {
                normals = new Vec3f[vertices.Length];
                for (int i = 0; i < normals.Length; i++)
                {
                    ReadOnlySpan<byte> n = structure.ReadBytes(4);
                    normals[i] = new Vec3f((sbyte)n[0] / 127f, (sbyte)n[1] / 127f, (sbyte)n[2] / 127f);
                }
            }

            uint[] colors = Array.Empty<uint>();
            if ((flags & 8) != 0)
            {
                colors = new uint[vertices.Length];
                for (int i = 0; i < colors.Length; i++)
                {
                    colors[i] = structure.ReadU32();
                }
            }

            var uv = new Vector2[RwbsReader.GetTexCoordSetCount(flags)][];
            for (int set = 0; set < uv.Length; set++)
            {
                uv[set] = new Vector2[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    uv[set][i] = new Vector2(structure.ReadF32(), structure.ReadF32());
                }
            }

            structure.RequireCount(triangleCount, 8);
            var triangles = new (int A, int B, int C, int Material)[(int)triangleCount];
            for (int i = 0; i < triangles.Length; i++)
            {
                ushort a = structure.ReadU16();
                ushort b = structure.ReadU16();
                ushort c = structure.ReadU16();
                long material = (long)materialBase + structure.ReadU16();
                if (a >= vertexCount || b >= vertexCount || c >= vertexCount || material >= materialCount)
                {
                    throw new InvalidDataException($"Invalid BSP triangle {i} in {chunk}");
                }

                triangles[i] = (a, b, c, (int)material);
            }

            structure.RequireEnd();
            return new BspSector(vertices, normals, colors, uv, triangles);
        }

        private static string ReadLightmapName(byte[] data, DffMaterial material)
        {
            foreach (RwbsChunk plugin in material.Extensions)
            {
                if (plugin.Type != 0x120)
                {
                    continue;
                }

                // The lightmap plugin preamble varies. Accept only a bounded RWBS texture.
                for (int p = plugin.PayloadOffset; p <= plugin.EndOffset - RwbsReader.HeaderSize; p++)
                {
                    if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)) != 6)
                    {
                        continue;
                    }

                    try
                    {
                        RwbsChunk texture = RwbsReader.ReadChunk(data, p, plugin.EndOffset);
                        string name = RwbsMaterials.ReadTextureNames(data, texture).Name;
                        if (name.Length != 0)
                        {
                            return name;
                        }
                    }
                    catch (InvalidDataException)
                    {
                        // A number in the preamble can look like a chunk type.
                    }
                }
            }

            return string.Empty;
        }
    }
}
