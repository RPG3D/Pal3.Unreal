using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;

namespace Pal3.Core.DataReader.Pol;

/// <summary>One level-zero DDS page. Keep the original BC1 blocks, including their row order.</summary>
public sealed class PolLightmapAtlas
{
    private const int Edge = 512;
    private const int Header = 128;
    private const int BlockBytes = 8;
    private const int Pitch = Edge / 4 * BlockBytes;
    // Large and small lightmaps are interleaved in POL order. Reuse open rows
    // of matching height without sorting the scene or buffering its textures.
    private readonly Dictionary<int, (int X, int Y)> _rows = new();
    private int _nextY;

    public readonly record struct Tile(string Name, Vector2 Offset, Vector2 Scale);
    public enum Result { Added, Full, Unsupported }
    private readonly List<Tile> _tiles = new();
    public IReadOnlyList<Tile> Tiles => _tiles;
    public byte[] Dds { get; } = new byte[Header + Pitch * (Edge / 4)];

    // A POL can reuse a name in several sections. Only relocate it if every use
    // is a baked layer with non-repeating UVs. Unreferenced vertices do not matter.
    public static HashSet<string> Candidates(PolFile model)
    {
        HashSet<string> eligible = new();
        HashSet<string> excluded = new();
        foreach (var mesh in model.Meshes)
        foreach (var section in mesh.Textures)
        {
            var names = section.Material.TextureFileNames;
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name) || name[0] != '^') continue;
                if (i == 0 && names.Length == 2 && HasUnitUvs(mesh, section)) eligible.Add(name);
                else excluded.Add(name);
            }
        }
        eligible.ExceptWith(excluded);
        return eligible;
    }

    private static bool HasUnitUvs(PolMesh mesh, PolTexture section)
    {
        if (mesh.VertexInfo.Uvs is not [var uv, ..] || uv == null ||
            uv.Length != mesh.VertexInfo.GameBoxPositions.Length) return false;
        foreach (int index in section.GameBoxTriangles)
        {
            if ((uint)index >= (uint)uv.Length || uv[index].X is not (>= 0 and <= 1)
                || uv[index].Y is not (>= 0 and <= 1)) return false;
        }
        return true;
    }

    public Result Add(string name, ReadOnlySpan<byte> source)
    {
        if (source.Length < Header || !source[..4].SequenceEqual("DDS "u8) ||
            !source.Slice(84, 4).SequenceEqual("DXT1"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(source[4..]) != 124 ||
            BinaryPrimitives.ReadInt32LittleEndian(source[76..]) != 32 ||
            (source[80] & 4) == 0 || BinaryPrimitives.ReadInt32LittleEndian(source[112..]) != 0)
            return Result.Unsupported;
        int w = BinaryPrimitives.ReadInt32LittleEndian(source[16..]);
        int h = BinaryPrimitives.ReadInt32LittleEndian(source[12..]);
        if (w is < 4 or > 128 || h is < 4 or > 128 || (w | h) % 4 != 0 ||
            source.Length - Header < w * h / 2) return Result.Unsupported;

        if (!_rows.TryGetValue(h, out var slot) || slot.X + w + 8 > Edge)
        {
            if (_nextY + h + 8 > Edge) return Result.Full;
            slot = (0, _nextY);
            _nextY += h + 8;
        }
        _rows[h] = (slot.X + w + 8, slot.Y);
        if (_tiles.Count == 0)
        {
            // Single level, no mip chain. Unused page blocks are opaque black.
            "DDS "u8.CopyTo(Dds);
            void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(Dds.AsSpan(offset), value);
            Put(4, 124);
            Put(8, 0x81007); // DDSD_CAPS | HEIGHT | WIDTH | PIXELFORMAT | LINEARSIZE
            Put(12, Edge);
            Put(16, Edge);
            Put(20, Dds.Length - Header);
            Put(76, 32);
            Put(80, 4); // DDPF_FOURCC
            "DXT1"u8.CopyTo(Dds.AsSpan(84));
            Put(108, 0x1000); // DDSCAPS_TEXTURE
        }

        // Copy the opposite edge into a one-block gutter on all four sides.
        // Bilinear samples at UV 0/1 see the original wrap, never the next tile.
        int rowBytes = w / 4 * BlockBytes;
        int rows = h / 4;
        int start = Header + slot.Y / 4 * Pitch + slot.X / 4 * BlockBytes;
        for (int row = -1; row <= rows; row++)
        {
            int sy = (row + rows) % rows;
            var src = source.Slice(Header + sy * rowBytes, rowBytes);
            var dest = Dds.AsSpan(start + (row + 1) * Pitch, rowBytes + 2 * BlockBytes);
            src[^BlockBytes..].CopyTo(dest);
            src.CopyTo(dest[BlockBytes..]);
            src[..BlockBytes].CopyTo(dest[^BlockBytes..]);
        }
        _tiles.Add(new Tile(name, new Vector2(slot.X + 4, slot.Y + 4) / Edge, new Vector2(w, h) / Edge));
        return Result.Added;
    }
}
