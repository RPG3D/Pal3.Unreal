namespace Pal5.Core.Formats;

using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;

// The player tests bit 5 in the byte grid, independently of CTR geometry.
// Both 00/20 (mountains) and DF/FF (towns) occur in the Steam maps.
public sealed class Pal5WalkGrid
{
    private readonly byte[] _cells;
    private readonly int _width, _height;
    private readonly float _cellSize;

    private Pal5WalkGrid(int width, int height, float cellSize, byte[] cells) =>
        (_width, _height, _cellSize, _cells) = (width, height, cellSize, cells);

    public bool Allows(Vector2 p)
    {
        int x = (int)MathF.Floor(p.X / _cellSize), z = (int)MathF.Floor(p.Y / _cellSize);
        return (uint)x < _width && (uint)z < _height && (_cells[z * _width + x] & 0x20) != 0;
    }

    public static Pal5WalkGrid? Read(byte[] file)
    {
        if (file.Length < 29 || BitConverter.ToInt32(file, 0) != 123457 ||
            BitConverter.ToInt32(file, 4) != 2) return null; // legacy LZO/bit-packed variants

        int size = BitConverter.ToInt32(file, 8);
        if (size is <= 28 or > 32 * 1024 * 1024) throw new InvalidDataException("Bad BPD size");
        // The four altered bytes are at absolute file offsets 22,24,26,28.
        var payload = file.AsSpan(12).ToArray();
        for (int i = 0; i < 4; i++) payload[10 + i * 2] ^= "ddkd"u8[i];
        using var zip = new ZLibStream(new MemoryStream(payload, false), CompressionMode.Decompress);
        Span<byte> header = stackalloc byte[16];
        zip.ReadExactly(header);
        int width = BinaryPrimitives.ReadInt32LittleEndian(header);
        int height = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        float unit = Pal.Compat.MathUtil.ReadSingleLittleEndian(header[8..]);
        int divisions = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        if (width <= 0 || height <= 0 || (long)width * height > size - 28 ||
            !float.IsFinite(unit) || unit <= 0 || divisions <= 0)
            throw new InvalidDataException("Bad BPD dimensions");
        var cells = new byte[width * height];
        zip.ReadExactly(cells);
        // Consume any auxiliary records and validate the declared length.
        int remaining = size - 28 - cells.Length;
        Span<byte> tail = stackalloc byte[256];
        while (remaining > 0)
        {
            int count = Math.Min(remaining, tail.Length);
            zip.ReadExactly(tail[..count]);
            remaining -= count;
        }
        if (zip.ReadByte() != -1) throw new InvalidDataException("Excess BPD data");
        return new Pal5WalkGrid(width, height, unit / divisions, cells);
    }
}
